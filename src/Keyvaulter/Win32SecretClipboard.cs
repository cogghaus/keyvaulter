using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Keyvaulter;

/// <summary>
/// The Windows clipboard via the Win32 API (not clip.exe). The text goes on as real memory, not delayed
/// rendering, so it outlives this process, together with the formats that keep it out of Win+V history,
/// cloud sync and clipboard monitors. Not covered by unit tests: it needs a real clipboard.
/// </summary>
public sealed class Win32SecretClipboard : ISecretClipboard
{
    private const uint CF_UNICODETEXT = 13;
    private const uint GMEM_MOVEABLE = 0x0002;
    private const int OpenAttempts = 10;
    private const int OpenRetryDelayMs = 20;
    private static readonly IntPtr HWND_MESSAGE = new(-3);

    public uint Put(string value)
    {
        // A message-only window owns the clipboard: with a NULL owner, EmptyClipboard leaves the owner NULL
        // and SetClipboardData can fail. The window is never visible.
        var hwnd = CreateWindowExW(0, "STATIC", null, 0, 0, 0, 0, 0, HWND_MESSAGE, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (hwnd == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());

        var open = false;
        try
        {
            OpenWithRetry(hwnd);
            open = true;

            if (!EmptyClipboard()) throw new Win32Exception(Marshal.GetLastWin32Error());

            SetText(value);
            SetFormat("ExcludeClipboardContentFromMonitorProcessing", 0);
            SetFormat("CanIncludeInClipboardHistory", 0);
            SetFormat("CanUploadToCloudClipboard", 0);

            open = false;
            if (!CloseClipboard()) throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        finally
        {
            if (open) CloseClipboard();
            DestroyWindow(hwnd);
        }

        return GetClipboardSequenceNumber();
    }

    public bool ClearIfUnchanged(uint sequence)
    {
        OpenWithRetry(IntPtr.Zero);
        try
        {
            // Compared while the clipboard is open, so nothing can change between the check and the clear.
            if (GetClipboardSequenceNumber() != sequence) return false;
            if (!EmptyClipboard()) throw new Win32Exception(Marshal.GetLastWin32Error());
            return true;
        }
        finally
        {
            CloseClipboard();
        }
    }

    private static void OpenWithRetry(IntPtr owner)
    {
        for (var attempt = 1; ; attempt++)
        {
            if (OpenClipboard(owner)) return;
            var error = Marshal.GetLastWin32Error();
            if (attempt >= OpenAttempts) throw new Win32Exception(error);
            Thread.Sleep(OpenRetryDelayMs); // another program has it open for a moment
        }
    }

    private static void SetText(string value)
    {
        var chars = value.ToCharArray();
        var bytes = (chars.Length + 1) * sizeof(char); // + the terminating NUL
        var handle = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)bytes);
        if (handle == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        var owned = true;
        try
        {
            var ptr = GlobalLock(handle);
            if (ptr == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                Marshal.Copy(chars, 0, ptr, chars.Length);
                Marshal.WriteInt16(ptr, chars.Length * sizeof(char), 0);
            }
            finally
            {
                GlobalUnlock(handle);
            }

            if (SetClipboardData(CF_UNICODETEXT, handle) == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            owned = false; // the system owns the memory now
        }
        finally
        {
            Array.Clear(chars); // our managed copy
            if (owned) FreeZeroed(handle, bytes);
        }
    }

    /// <summary>Registers a clipboard format and sets it to a DWORD (the content is irrelevant for the Exclude format).</summary>
    private static void SetFormat(string name, uint dword)
    {
        var format = RegisterClipboardFormatW(name);
        if (format == 0) throw new Win32Exception(Marshal.GetLastWin32Error());

        var handle = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)sizeof(uint));
        if (handle == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        var owned = true;
        try
        {
            var ptr = GlobalLock(handle);
            if (ptr == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            try { Marshal.WriteInt32(ptr, unchecked((int)dword)); }
            finally { GlobalUnlock(handle); }

            if (SetClipboardData(format, handle) == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            owned = false;
        }
        finally
        {
            if (owned) FreeZeroed(handle, sizeof(uint));
        }
    }

    private static void FreeZeroed(IntPtr handle, int bytes)
    {
        var ptr = GlobalLock(handle);
        if (ptr != IntPtr.Zero)
        {
            Marshal.Copy(new byte[bytes], 0, ptr, bytes);
            GlobalUnlock(handle);
        }
        GlobalFree(handle);
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool OpenClipboard(IntPtr hWndNewOwner);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern uint RegisterClipboardFormatW(string lpszFormat);

    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowExW(uint dwExStyle, string lpClassName, string? lpWindowName, uint dwStyle,
        int x, int y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalAlloc(uint uFlags, UIntPtr dwBytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalLock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalUnlock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalFree(IntPtr hMem);
}
