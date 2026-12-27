using System.Runtime.InteropServices;
using System.Text;

namespace Keyvaulter;

/// <summary>The clipboard as its owner sees it. X11: the owner is a live process that answers paste requests.</summary>
internal interface IClipboardOwnership : IDisposable
{
    /// <summary>Take the clipboard with this text.</summary>
    void Own(byte[] utf8);

    /// <summary>Answer paste requests for up to <paramref name="max"/>. False once something else was copied.</summary>
    bool Serve(TimeSpan max);

    /// <summary>Empty the clipboard, only if it is still ours. True when none of our content is left on it.</summary>
    bool Release();

    /// <summary>
    /// For when the connection behind this ownership is lost: over a new one, empty the clipboard if it still holds
    /// this text. True when it no longer does.
    /// </summary>
    bool ClearIfHolding(byte[] utf8);
}

/// <summary>
/// The hidden helper that owns the clipboard on Linux while a copied secret is on it. It gets the value on its
/// stdin (never argv, the environment or disk), and clears the clipboard after the delay, when told to, when it is
/// asked to stop, or when the command that started it goes away before giving a delay. It never prints the value.
/// </summary>
/// <remarks>
/// Lines in: the value as base64, then "after SECONDS" or "clear". "clear" also works after "after SECONDS".
/// Lines out, one per line in: "set", "failed-clean", "failed" or "unavailable CAUSE"; then "armed", "cleared" or "failed".
/// </remarks>
internal static class ClipboardHolder
{
    public const string Command = "__hold-clipboard";
    public const string Set = "set";
    public const string Armed = "armed";
    public const string Cleared = "cleared";
    public const string Failed = "failed";
    public const string FailedClean = "failed-clean";
    public const string Unavailable = "unavailable ";
    public const string Clear = "clear";
    public const string After = "after ";

    private static readonly TimeSpan Slice = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan ShortSlice = TimeSpan.FromMilliseconds(20);

    /// <summary>How long to wait for the delay after the value was set; then clear.</summary>
    internal static readonly TimeSpan CommandWait = TimeSpan.FromSeconds(30);

    /// <param name="elapsed">Time since an arbitrary start.</param>
    public static int Run(TextReader input, TextWriter output, Func<IClipboardOwnership> open, Func<TimeSpan> elapsed, CancellationToken stop)
    {
        IClipboardOwnership? clipboard = null;
        byte[]? value = null;
        try
        {
            try
            {
                var line = input.ReadLine();
                if (line == null) return App.Usage;
                value = Convert.FromBase64String(line);
                clipboard = open();
            }
            catch (ClipboardUnavailableException ex)
            {
                Reply(output, Unavailable + ex.Cause);
                return App.BackendError;
            }
            catch
            {
                Reply(output, FailedClean);
                return App.BackendError;
            }

            try
            {
                clipboard.Own(value);
            }
            catch
            {
                Reply(output, TryClear(clipboard, value) ? FailedClean : Failed);
                return App.BackendError;
            }
            Reply(output, Set);

            // Keep answering paste requests while waiting for the next line.
            var next = Task.Run(input.ReadLine, CancellationToken.None);
            var giveUp = elapsed() + CommandWait;
            var ours = true;
            while (!next.IsCompleted && elapsed() < giveUp && !stop.IsCancellationRequested)
            {
                if (ours) ours = clipboard.Serve(ShortSlice);
                else next.Wait(ShortSlice); // something else was copied already; still answer the command
            }

            if (!next.IsCompletedSuccessfully || !TryParseAfter(next.Result, out var seconds))
            {
                // "clear", end of input (the command died), a bad line, no line in time, or a stop signal.
                var cleared = TryClear(clipboard, value);
                Reply(output, cleared ? Cleared : Failed);
                return cleared ? App.Ok : App.BackendError;
            }

            var deadline = elapsed() + TimeSpan.FromSeconds(seconds);
            Reply(output, Armed);
            // End of input is normal now (the command is done); only "clear" (it missed our answer) ends the wait.
            next = Task.Run(input.ReadLine, CancellationToken.None);
            while (!stop.IsCancellationRequested)
            {
                if (next.IsCompletedSuccessfully && next.Result == Clear)
                {
                    var cleared = TryClear(clipboard, value);
                    Reply(output, cleared ? Cleared : Failed);
                    return cleared ? App.Ok : App.BackendError;
                }
                var left = deadline - elapsed();
                if (left <= TimeSpan.Zero) break;
                if (!clipboard.Serve(left < Slice ? left : Slice)) return App.Ok; // something else was copied: leave it alone
            }
            return TryClear(clipboard, value) ? App.Ok : App.BackendError;
        }
        catch
        {
            // The display connection was lost, for example because Xwayland restarted. Silent: nobody is listening.
            return clipboard != null && value != null && TryClear(clipboard, value) ? App.Ok : App.BackendError;
        }
        finally
        {
            if (value != null) Array.Clear(value);
            clipboard?.Dispose();
        }
    }

    /// <summary>The production wiring. Not covered by unit tests: it needs a real display.</summary>
    public static int RunProcess(string[] args)
    {
        if (args.Length != 1) return App.Usage;

        // Leave the terminal's session, so closing the terminal or Ctrl+C does not end us.
        _ = setsid();

        using var stop = new CancellationTokenSource();
        void OnSignal(PosixSignalContext c)
        {
            c.Cancel = true; // clear first, then exit normally
            stop.Cancel();
        }
        using var term = PosixSignalRegistration.Create(PosixSignal.SIGTERM, OnSignal);
        using var hup = PosixSignalRegistration.Create(PosixSignal.SIGHUP, OnSignal);
        using var intr = PosixSignalRegistration.Create(PosixSignal.SIGINT, OnSignal);

        // The monotonic clock stands still while the machine sleeps and the wall clock can be set back, so use
        // whichever is further along: that can only clear early, never late.
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var start = DateTime.UtcNow;
        TimeSpan Elapsed()
        {
            var wall = DateTime.UtcNow - start;
            return wall > watch.Elapsed ? wall : watch.Elapsed;
        }

        using var input = new StreamReader(Console.OpenStandardInput(), Encoding.ASCII);
        using var output = new StreamWriter(Console.OpenStandardOutput(), Encoding.ASCII) { AutoFlush = true };
        return Run(input, output, () => new X11Clipboard(), Elapsed, stop.Token);
    }

    private static bool TryParseAfter(string? line, out int seconds)
    {
        seconds = 0;
        return line != null && line.StartsWith(After, StringComparison.Ordinal)
            && int.TryParse(line.AsSpan(After.Length), System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out seconds)
            && seconds is >= 1 and <= ArgParser.MaxClearSeconds;
    }

    private static bool TryClear(IClipboardOwnership clipboard, byte[] value)
    {
        try { if (clipboard.Release()) return true; }
        catch { } // the connection may be gone, while the desktop still has its own copy of the text
        try { return clipboard.ClearIfHolding(value); }
        catch { return false; }
    }

    private static void Reply(TextWriter output, string line)
    {
        try { output.WriteLine(line); }
        catch (IOException) { } // the command is gone; the caller of Reply still does its clean-up
    }

    [DllImport("libc", SetLastError = true)]
    private static extern int setsid();
}
