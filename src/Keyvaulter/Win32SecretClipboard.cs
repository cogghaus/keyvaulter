namespace Keyvaulter;

/// <summary>
/// The Windows clipboard via the Win32 API (not clip.exe), set as real memory (not delayed rendering) so it
/// outlives this process, with the formats that keep it out of Win+V history, cloud sync and clipboard monitors.
/// The raw calls sit behind <see cref="IClipboardApi"/>; the order and failure handling here are unit tested.
/// </summary>
public sealed class Win32SecretClipboard : ISecretClipboard
{
    internal const string ExcludeFromMonitor = "ExcludeClipboardContentFromMonitorProcessing";
    internal const string CanIncludeInHistory = "CanIncludeInClipboardHistory";
    internal const string CanUploadToCloud = "CanUploadToCloudClipboard";

    private readonly IClipboardApi _api;

    public Win32SecretClipboard() : this(new Win32ClipboardApi()) { }

    internal Win32SecretClipboard(IClipboardApi api) => _api = api;

    /// <summary>
    /// Exclusion formats first, the text last: if anything fails part way, the text was never on the clipboard
    /// without its exclusions. Any failure after EmptyClipboard empties the clipboard again before the single close.
    /// </summary>
    /// <exception cref="ClipboardSetException">Carries whether nothing of ours is left on the clipboard.</exception>
    public uint Put(string value)
    {
        try
        {
            _api.Open(ownerWindow: true);
        }
        catch
        {
            throw new ClipboardSetException(cleared: true); // never opened: nothing of ours is there
        }

        try
        {
            _api.Empty();
            _api.SetFormat(ExcludeFromMonitor, 0);
            _api.SetFormat(CanIncludeInHistory, 0);
            _api.SetFormat(CanUploadToCloud, 0);
            _api.SetText(value);
        }
        catch
        {
            var cleared = Attempt(_api.Empty);
            Attempt(_api.Close);
            throw new ClipboardSetException(cleared);
        }

        try
        {
            _api.Close();
        }
        catch
        {
            // The content is set but the close failed, so no clear was arranged: make a fresh pass to empty it.
            throw new ClipboardSetException(CleanUpPass());
        }

        return _api.SequenceNumber();
    }

    public bool ClearIfUnchanged(uint sequence)
    {
        _api.Open(ownerWindow: false);
        try
        {
            // Compared while the clipboard is open, so nothing can change between the check and the clear.
            if (_api.SequenceNumber() != sequence) return false;
            _api.Empty();
            return true;
        }
        finally
        {
            _api.Close();
        }
    }

    private bool CleanUpPass()
    {
        try
        {
            _api.Open(ownerWindow: false);
        }
        catch
        {
            return false;
        }

        var emptied = Attempt(_api.Empty);
        return Attempt(_api.Close) && emptied;
    }

    private static bool Attempt(Action step)
    {
        try
        {
            step();
            return true;
        }
        catch
        {
            return false;
        }
    }
}
