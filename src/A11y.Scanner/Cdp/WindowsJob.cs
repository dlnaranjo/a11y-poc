using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace A11y.Scanner.Cdp;

/// <summary>
/// Everything the scanner browser starts, in one job that Windows closes for us. A browser is not one process but a dozen (a main process,
/// a renderer for each page, a network service, a GPU process, crash handlers), and some of them can outlive the one that was started.
/// Every process belongs to the job, and the job is set to kill its processes when it is closed, so when a scan ends, when the service stops,
/// or when the program dies in the middle of a scan, no browser process is left running and no window of it is left on the desktop.
///
/// This is not about hiding anything. A headless browser started this way was measured on this machine with a sample every 20 milliseconds:
/// none of its windows is ever visible on the desktop of the user. See the tests.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsJob : IDisposable
{
    private const uint CreateSuspended = 0x00000004;
    private const uint CreateNoWindow = 0x08000000;
    private const uint JobObjectLimitKillOnJobClose = 0x00002000;
    private const int JobObjectBasicProcessIdListClass = 3;
    private const int JobObjectExtendedLimitInformationClass = 9;
    private const int MostProcesses = 512;

    private IntPtr _job;

    private WindowsJob(IntPtr job) => _job = job;

    /// <summary>Creates a job that kills everything in it when it is closed.</summary>
    public static WindowsJob Create()
    {
        var job = CreateJobObjectW(IntPtr.Zero, null);
        if (job == IntPtr.Zero)
        {
            throw new InvalidOperationException($"Windows did not allow a job for the browser (error {Marshal.GetLastWin32Error()}).");
        }

        var limits = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
        limits.BasicLimitInformation.LimitFlags = JobObjectLimitKillOnJobClose;
        var size = Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(limits, buffer, false);
            if (!SetInformationJobObject(job, JobObjectExtendedLimitInformationClass, buffer, (uint)size))
            {
                var error = Marshal.GetLastWin32Error();
                CloseHandle(job);
                throw new InvalidOperationException($"Windows did not allow the job to close the browser with it (error {error}).");
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }

        return new WindowsJob(job);
    }

    /// <summary>
    /// Starts the program inside the job. It starts suspended and is put in the job before it runs a single instruction, so that nothing
    /// it starts later can escape. If it cannot be put in the job it is stopped and an error is raised: it never runs outside.
    /// When a desktop is given (the full name of a <see cref="HiddenDesktop"/>), the program and everything it starts open their windows there.
    /// </summary>
    public Process Start(string executable, IReadOnlyList<string> arguments, string? desktop = null)
    {
        var command = new StringBuilder(Quote(executable));
        foreach (var argument in arguments)
        {
            command.Append(' ').Append(Quote(argument));
        }

        var startup = new STARTUPINFO { cb = Marshal.SizeOf<STARTUPINFO>(), lpDesktop = desktop };
        if (!CreateProcessW(null, command, IntPtr.Zero, IntPtr.Zero, false, CreateSuspended | CreateNoWindow, IntPtr.Zero, null, ref startup, out var info))
        {
            throw new InvalidOperationException($"The browser could not be started (error {Marshal.GetLastWin32Error()}).");
        }

        try
        {
            if (!AssignProcessToJobObject(_job, info.hProcess))
            {
                var error = Marshal.GetLastWin32Error();
                TerminateProcess(info.hProcess, 1);
                throw new InvalidOperationException($"The browser could not be put in its job, so it was not started (error {error}).");
            }

            if (ResumeThread(info.hThread) == uint.MaxValue)
            {
                var error = Marshal.GetLastWin32Error();
                TerminateProcess(info.hProcess, 1);
                throw new InvalidOperationException($"The browser could not be resumed (error {error}).");
            }

            return Process.GetProcessById(info.dwProcessId);
        }
        finally
        {
            CloseHandle(info.hThread);
            CloseHandle(info.hProcess);
        }
    }

    /// <summary>The ids of the processes that are in the job right now: the browser and every helper it started.</summary>
    public IReadOnlyList<int> ProcessIds()
    {
        if (_job == IntPtr.Zero)
        {
            return Array.Empty<int>();
        }

        // The structure is two counts followed by the ids, each as wide as a pointer.
        var size = 8 + MostProcesses * IntPtr.Size;
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (!QueryInformationJobObject(_job, JobObjectBasicProcessIdListClass, buffer, (uint)size, IntPtr.Zero))
            {
                return Array.Empty<int>();
            }

            var listed = Marshal.ReadInt32(buffer, 4);
            var ids = new List<int>(listed);
            for (var index = 0; index < listed; index++)
            {
                ids.Add((int)Marshal.ReadIntPtr(buffer, 8 + index * IntPtr.Size));
            }

            return ids;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <summary>Closing the job kills every process in it.</summary>
    public void Dispose()
    {
        if (_job != IntPtr.Zero)
        {
            CloseHandle(_job);
            _job = IntPtr.Zero;
        }
    }

    private static string Quote(string text) =>
        text.Length > 0 && text.IndexOfAny(new[] { ' ', '\t', '"' }) < 0 ? text : "\"" + text.Replace("\"", "\\\"") + "\"";

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFO
    {
        public int cb;
        public string? lpReserved;
        public string? lpDesktop;
        public string? lpTitle;
        public int dwX;
        public int dwY;
        public int dwXSize;
        public int dwYSize;
        public int dwXCountChars;
        public int dwYCountChars;
        public int dwFillAttribute;
        public int dwFlags;
        public short wShowWindow;
        public short cbReserved2;
        public IntPtr lpReserved2;
        public IntPtr hStdInput;
        public IntPtr hStdOutput;
        public IntPtr hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        public IntPtr hProcess;
        public IntPtr hThread;
        public int dwProcessId;
        public int dwThreadId;
    }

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
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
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

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateProcessW(
        string? application, StringBuilder commandLine, IntPtr processAttributes, IntPtr threadAttributes, bool inheritHandles,
        uint creationFlags, IntPtr environment, string? currentDirectory, ref STARTUPINFO startup, out PROCESS_INFORMATION information);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateJobObjectW(IntPtr attributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(IntPtr job, int informationClass, IntPtr information, uint length);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool QueryInformationJobObject(IntPtr job, int informationClass, IntPtr information, uint length, IntPtr returnLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint ResumeThread(IntPtr thread);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateProcess(IntPtr process, uint exitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);
}
