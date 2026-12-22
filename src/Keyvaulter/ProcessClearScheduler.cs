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
    private const int JobObjectExtendedLimitInformation = 9;
    private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x00002000;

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
        if (error == ERROR_ACCESS_DENIED)
        {
            // Without breakaway the helper stays in this process's job. If that job kills its members when it
            // closes (a terminal that does so), the helper would die with the terminal and never clear anything.
            switch (JobKillsMembersOnClose())
            {
                case true: throw new ClearHelperException("this terminal would end the clear helper");
                case null: throw new ClearHelperException("could not tell whether this terminal would end the clear helper");
            }
            if (TryCreate(exe, commandLine, workDir, common, out error)) return;
        }
        throw new Win32Exception(error);
    }

    /// <summary>True: the current job has KILL_ON_JOB_CLOSE. False: no such limit (or no job). Null: could not tell.</summary>
    private static bool? JobKillsMembersOnClose()
    {
        if (!IsProcessInJob(GetCurrentProcess(), IntPtr.Zero, out var inJob)) return null;
        if (!inJob) return false;
        var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
        if (!QueryInformationJobObject(IntPtr.Zero, JobObjectExtendedLimitInformation, ref info,
                Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>(), out _)) return null;
        return (info.BasicLimitInformation.LimitFlags & JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE) != 0;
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

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount;
        public ulong ReadTransferCount, WriteTransferCount, OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool IsProcessInJob(IntPtr processHandle, IntPtr jobHandle, out bool result);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool QueryInformationJobObject(IntPtr hJob, int infoClass,
        ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION lpInfo, int cbInfoLength, out int lpReturnLength);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);
}
