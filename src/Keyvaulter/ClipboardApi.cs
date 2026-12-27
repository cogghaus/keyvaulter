namespace Keyvaulter;

/// <summary>
/// The raw clipboard calls, one method per Win32 step, so the Put and ClearIfUnchanged logic can be tested
/// with a fake that records the call order. The production implementation is <see cref="Win32ClipboardApi"/>.
/// </summary>
internal interface IClipboardApi
{
    /// <summary>OpenClipboard, retrying briefly when busy. With <paramref name="ownerWindow"/> a hidden message-only window owns it.</summary>
    void Open(bool ownerWindow);

    void Empty();

    /// <summary>Register the named clipboard format and set it to a DWORD (the content is irrelevant for the Exclude format).</summary>
    void SetFormat(string name, uint dword);

    /// <summary>Set CF_UNICODETEXT from real (not delay-rendered) memory.</summary>
    void SetText(string value);

    /// <summary>CloseClipboard, and destroy the owner window if there was one.</summary>
    void Close();

    uint SequenceNumber();
}

/// <summary>
/// Setting the clipboard failed. Carries no value and no inner exception. <see cref="Cleared"/> is true when
/// nothing of ours is left on the clipboard, false when even the clean-up failed.
/// </summary>
public sealed class ClipboardSetException : Exception
{
    public bool Cleared { get; }

    public ClipboardSetException(bool cleared)
        : base(cleared ? "could not set the clipboard" : "could not set the clipboard and could not clear it")
    {
        Cleared = cleared;
    }
}

/// <summary>
/// There is no clipboard to use here (no display, missing library). Nothing was read or set.
/// <see cref="Cause"/> is a fixed phrase from our code, never a value.
/// </summary>
public sealed class ClipboardUnavailableException : Exception
{
    public string Cause { get; }

    public ClipboardUnavailableException(string cause) : base(cause)
    {
        Cause = cause;
    }
}

/// <summary>The clear helper cannot be relied on. <see cref="Cause"/> is a fixed phrase from our code, never a value.</summary>
public sealed class ClearHelperException : Exception
{
    public string Cause { get; }

    public ClearHelperException(string cause) : base(cause)
    {
        Cause = cause;
    }
}
