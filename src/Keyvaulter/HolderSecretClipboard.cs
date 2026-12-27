using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Keyvaulter;

/// <summary>A running <see cref="ClipboardHolder"/>, seen from the command that started it.</summary>
internal interface IHolderProcess
{
    int Id { get; }
    void WriteLine(string line);

    /// <summary>The next reply, or null when the holder ended or did not answer in time.</summary>
    string? ReadLine(TimeSpan timeout);

    /// <summary>Close its stdin. A holder that has no delay yet clears the clipboard and ends.</summary>
    void CloseInput();
}

/// <summary>
/// The Linux clipboard. There the clipboard has no content of its own: the program that copied must stay alive to
/// answer pastes. So one helper process both holds the value and clears it later, and it knows by itself when
/// something else was copied. Put starts it, Schedule gives it the delay and lets it go.
/// </summary>
internal sealed class HolderSecretClipboard(Func<IHolderProcess> start) : ISecretClipboard, IClipboardClearScheduler
{
    // Generous: the first X11 client of a session also has to wait for Xwayland to start.
    private static readonly TimeSpan SetTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan ReplyTimeout = TimeSpan.FromSeconds(5);

    private IHolderProcess? _holder;

    public uint Put(string value)
    {
        IHolderProcess holder;
        try
        {
            holder = start();
        }
        catch (ClipboardUnavailableException)
        {
            throw;
        }
        catch
        {
            throw new ClipboardSetException(cleared: true); // never started: nothing of ours is there
        }

        string? reply;
        try
        {
            holder.WriteLine(Convert.ToBase64String(Encoding.UTF8.GetBytes(value)));
            reply = holder.ReadLine(SetTimeout);
        }
        catch
        {
            reply = null;
        }

        if (reply == ClipboardHolder.Set)
        {
            _holder = holder;
            return (uint)holder.Id;
        }

        if (reply != null && reply.StartsWith(ClipboardHolder.Unavailable, StringComparison.Ordinal))
            throw new ClipboardUnavailableException(reply[ClipboardHolder.Unavailable.Length..]);
        if (reply == ClipboardHolder.FailedClean) throw new ClipboardSetException(cleared: true);

        // No usable answer: with its input closed the holder clears whatever it did set.
        try { holder.CloseInput(); } catch { }
        throw new ClipboardSetException(cleared: false);
    }

    public void Schedule(uint sequence, int seconds)
    {
        var holder = Current(sequence);
        holder.WriteLine(ClipboardHolder.After + seconds.ToString(CultureInfo.InvariantCulture));
        if (holder.ReadLine(ReplyTimeout) != ClipboardHolder.Armed)
            throw new ClearHelperException("the clipboard helper did not confirm the delay");
    }

    public bool ClearIfUnchanged(uint sequence)
    {
        var holder = Current(sequence);
        holder.WriteLine(ClipboardHolder.Clear);
        var reply = holder.ReadLine(ReplyTimeout);
        // When the delay was not confirmed in time, that confirmation can still arrive first.
        if (reply == ClipboardHolder.Armed) reply = holder.ReadLine(ReplyTimeout);
        // Throwing here makes the command say that the clipboard could not be cleared.
        return reply == ClipboardHolder.Cleared
            ? true
            : throw new InvalidOperationException("the clipboard helper did not confirm the clear");
    }

    private IHolderProcess Current(uint sequence) =>
        _holder != null && (uint)_holder.Id == sequence
            ? _holder
            : throw new InvalidOperationException("no clipboard helper is running for this content");
}

/// <summary>
/// Starts a copy of this program as the holder. Its command line is only the subcommand; the value goes through
/// a pipe. Not covered by unit tests: it starts a real process.
/// </summary>
internal sealed class HolderProcess : IHolderProcess
{
    private readonly Process _process;
    private readonly ReplyReader _replies;

    private HolderProcess(Process process)
    {
        _process = process;
        _replies = new ReplyReader(process.StandardOutput.ReadLineAsync);
    }

    public static IHolderProcess Start()
    {
        var exe = Environment.ProcessPath;
        if (exe == null || string.Equals(Path.GetFileNameWithoutExtension(exe), "dotnet", StringComparison.OrdinalIgnoreCase))
            throw new ClipboardUnavailableException("running under the dotnet host; use the published executable");

        var info = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            WorkingDirectory = "/",
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true, // it must not keep the terminal's (or a pipeline's) stderr open
            StandardInputEncoding = new UTF8Encoding(false),
        };
        info.ArgumentList.Add(ClipboardHolder.Command);
        return new HolderProcess(Process.Start(info) ?? throw new InvalidOperationException("the clipboard helper did not start"));
    }

    public int Id => _process.Id;

    public void WriteLine(string line)
    {
        _process.StandardInput.WriteLine(line);
        _process.StandardInput.Flush();
    }

    public string? ReadLine(TimeSpan timeout) => _replies.Next(timeout);

    public void CloseInput() => _process.StandardInput.Close();
}

/// <summary>Reads replies with a timeout. A read that timed out stays pending and serves the next call.</summary>
internal sealed class ReplyReader(Func<Task<string?>> readLine)
{
    private Task<string?>? _pending;

    public string? Next(TimeSpan timeout)
    {
        _pending ??= readLine();
        if (!_pending.Wait(timeout)) return null;
        var line = _pending.Result;
        _pending = null;
        return line;
    }
}
