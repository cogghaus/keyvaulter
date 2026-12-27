namespace Keyvaulter;

/// <summary>All console and clipboard access goes through this so tests can drive it.</summary>
public interface IConsoleIO
{
    void WriteOut(string line);
    void WriteErr(string line);

    /// <summary>Prompt for a value with no echo. Null when no input is available.</summary>
    string? ReadHidden(string prompt);

    /// <summary>Prompt for visible input (used for the remove confirmation). Null when not interactive.</summary>
    string? ReadLine(string prompt);

    /// <summary>One line from redirected stdin. Null at end of input.</summary>
    string? ReadStdinLine();

    /// <summary>True when stdin is redirected (piped or from a file), so --stdin has input to read.</summary>
    bool IsInputRedirected { get; }

    /// <summary>The clipboard text, or null when it holds none. Throws ClipboardUnavailableException when there is no clipboard.</summary>
    string? ReadClipboard();

    /// <summary>Empty the clipboard. Never throws.</summary>
    void ClearClipboard();
}
