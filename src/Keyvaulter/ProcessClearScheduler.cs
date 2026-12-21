using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace Keyvaulter;

/// <summary>
/// Starts a hidden, detached copy of this program (the __clear-clipboard helper) that outlives the command.
/// Its command line is the quoted exe path plus the subcommand and two numbers, nothing else; it inherits no
/// handles, reads no config and never sees the secret. Not covered by unit tests: it starts a real process.
/// </summary>
public sealed class ProcessClearScheduler : IClipboardClearScheduler
{
    private const uint CREATE_NEW_PROCESS_GROUP = 0x00000200;
    private const uint CREATE_NO_WINDOW = 0x08000000;
    private const uint CREATE_BREAKAWAY_FROM_JOB = 0x01000000;
    private const uint STARTF_USESHOWWINDOW = 0x00000001;
    private const ushort SW_HIDE = 0;
    private const int ERROR_ACCESS_DENIED = 5;

    public void Schedule(uint sequence, int seconds)
    {
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("the program path is unknown");
        if (string.Equals(Path.GetFileNameWithoutExtension(exe), "dotnet", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("running under the dotnet host; use the published executable");

        var commandLine = "\"" + exe + "\" " + string.Join(' ', ClipboardClearHelper.BuildArgs(sequence, seconds));
        var workDir = Path.GetDirectoryName(exe);

        var common = CREATE_NO_WINDOW | CREATE_NEW_PROCESS_GROUP;
        if (TryCreate(exe, commandLine, workDir, common | CREATE_BREAKAWAY_FROM_JOB, out var error)) return;
        // A job that forbids breakaway refuses with access denied: retry once without it.
        if (error == ERROR_ACCESS_DENIED && TryCreate(exe, commandLine, workDir, common, out error)) return;
        throw new Win32Exception(error);
    }

    private static bool TryCreate(string exe, string commandLine, string? workDir, uint flags, out int error)
    {
        var si = new STARTUPINFO { cb = Marshal.SizeOf<STARTUPINFO>(), dwFlags = STARTF_USESHOWWINDOW, wShowWindow = SW_HIDE };
        var line = new StringBuilder(commandLine); // CreateProcess may write to this buffer
        var ok = CreateProcessW(exe, line, IntPtr.Zero, IntPtr.Zero, false, flags, IntPtr.Zero, workDir, ref si, out var pi);
        error = ok ? 0 : Marshal.GetLastWin32Error();
        if (!ok) return false;
        CloseHandle(pi.hThread);
        CloseHandle(pi.hProcess);
        return true;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFO
    {
        public int cb;
        public string? lpReserved;
        public string? lpDesktop;
        public string? lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute;
        public uint dwFlags;
        public ushort wShowWindow;
        public ushort cbReserved2;
        public IntPtr lpReserved2;
        public IntPtr hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        public IntPtr hProcess;
        public IntPtr hThread;
        public int dwProcessId;
        public int dwThreadId;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateProcessW(string lpApplicationName, StringBuilder lpCommandLine,
        IntPtr lpProcessAttributes, IntPtr lpThreadAttributes, bool bInheritHandles, uint dwCreationFlags,
        IntPtr lpEnvironment, string? lpCurrentDirectory, ref STARTUPINFO lpStartupInfo, out PROCESS_INFORMATION lpProcessInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);
}
