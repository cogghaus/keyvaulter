using System.Runtime.InteropServices;
using System.Text;

namespace Keyvaulter;

/// <summary>The real console: hidden prompt via ReadKey, clipboard via user32 on Windows and X11 on Linux.</summary>
public sealed class SystemConsoleIO : IConsoleIO
{
    public void WriteOut(string line) => Console.Out.WriteLine(line);
    public void WriteErr(string line) => Console.Error.WriteLine(line);

    public string? ReadHidden(string prompt)
    {
        if (Console.IsInputRedirected) return null;
        Console.Error.Write(prompt);
        var sb = new StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter) break;
            if (key.Key == ConsoleKey.Backspace)
            {
                if (sb.Length > 0) sb.Length--;
                continue;
            }
            if (!char.IsControl(key.KeyChar)) sb.Append(key.KeyChar);
        }
        Console.Error.WriteLine();
        return sb.ToString();
    }

    public string? ReadLine(string prompt)
    {
        if (Console.IsInputRedirected) return null;
        Console.Error.Write(prompt);
        return Console.ReadLine();
    }

    public bool IsInputRedirected => Console.IsInputRedirected;

    public string? ReadStdinLine() => Console.In.ReadLine();

    public string? ReadClipboard()
    {
        if (OperatingSystem.IsLinux()) return X11Clipboard.ReadText();
        if (!OperatingSystem.IsWindows() || !TryOpen()) return null;
        try
        {
            var h = NativeMethods.GetClipboardData(NativeMethods.CF_UNICODETEXT);
            if (h == IntPtr.Zero) return null;
            var p = NativeMethods.GlobalLock(h);
            if (p == IntPtr.Zero) return null;
            try { return Marshal.PtrToStringUni(p); }
            finally { NativeMethods.GlobalUnlock(h); }
        }
        finally { NativeMethods.CloseClipboard(); }
    }

    public void ClearClipboard()
    {
        if (OperatingSystem.IsLinux())
        {
            bool cleared;
            try { cleared = X11Clipboard.Clear(); }
            catch (ClipboardUnavailableException)
            {
                // Over SSH and the like there is no clipboard to clear. On a desktop there is one, out of our reach.
                if (NoDesktop()) return;
                cleared = false;
            }
            catch { cleared = false; }
            if (!cleared) WriteErr("warning: the clipboard could not be cleared; clear it yourself.");
            return;
        }
        if (!OperatingSystem.IsWindows() || !TryOpen()) return;
        try { NativeMethods.EmptyClipboard(); }
        finally { NativeMethods.CloseClipboard(); }
    }

    private static bool NoDesktop() =>
        string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"))
        && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));

    // Another process can hold the clipboard for a moment; retry briefly.
    private static bool TryOpen()
    {
        for (var i = 0; i < 10; i++)
        {
            if (NativeMethods.OpenClipboard(IntPtr.Zero)) return true;
            Thread.Sleep(20);
        }
        return false;
    }

    private static class NativeMethods
    {
        public const uint CF_UNICODETEXT = 13;

        [DllImport("user32.dll", SetLastError = true)] public static extern bool OpenClipboard(IntPtr hWndNewOwner);
        [DllImport("user32.dll", SetLastError = true)] public static extern bool CloseClipboard();
        [DllImport("user32.dll", SetLastError = true)] public static extern bool EmptyClipboard();
        [DllImport("user32.dll", SetLastError = true)] public static extern IntPtr GetClipboardData(uint uFormat);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern IntPtr GlobalLock(IntPtr hMem);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern bool GlobalUnlock(IntPtr hMem);
    }
}
