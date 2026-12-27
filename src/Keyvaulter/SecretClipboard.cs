using System.Globalization;

namespace Keyvaulter;

/// <summary>
/// Puts a secret on the clipboard so history and cloud sync skip it, and clears it later only if it is still ours.
/// The production implementations are <see cref="Win32SecretClipboard"/> and, on Linux, <see cref="HolderSecretClipboard"/>.
/// </summary>
public interface ISecretClipboard
{
    /// <summary>
    /// Set the clipboard text. Returns a number that identifies this content: the clipboard sequence number on
    /// Windows, the holder's process id on Linux.
    /// </summary>
    uint Put(string value);

    /// <summary>Empty the clipboard only when it still holds the content <paramref name="sequence"/> identifies. True if it was cleared.</summary>
    bool ClearIfUnchanged(uint sequence);
}

/// <summary>Arranges for the clipboard to be cleared after a delay, outliving the command.</summary>
public interface IClipboardClearScheduler
{
    void Schedule(uint sequence, int seconds);
}

/// <summary>The hidden helper subcommand that does the delayed clear. Numbers only, never a value.</summary>
public static class ClipboardClearHelper
{
    public const string Command = "__clear-clipboard";

    /// <summary>The helper's whole argument list: the subcommand and two numbers.</summary>
    public static string[] BuildArgs(uint sequence, int seconds) =>
        new[] { Command, "--seq", sequence.ToString(CultureInfo.InvariantCulture), "--after", seconds.ToString(CultureInfo.InvariantCulture) };

    /// <summary>Wait, then clear if unchanged. Prints nothing. Returns an exit code (0 done, 2 bad arguments, 4 failed).</summary>
    public static async Task<int> RunAsync(string[] args, ISecretClipboard clipboard, Func<TimeSpan, CancellationToken, Task> delay, CancellationToken ct = default)
    {
        if (args.Length != 5 || args[0] != Command || args[1] != "--seq" || args[3] != "--after"
            || !uint.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out var sequence)
            || !int.TryParse(args[4], NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            || seconds is < 1 or > ArgParser.MaxClearSeconds)
            return App.Usage;

        try
        {
            await delay(TimeSpan.FromSeconds(seconds), ct);
            clipboard.ClearIfUnchanged(sequence);
            return App.Ok;
        }
        catch
        {
            return App.BackendError; // silent: this process has no console
        }
    }
}
