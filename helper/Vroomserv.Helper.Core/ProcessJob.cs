using System.Collections;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace Vroomserv.Helper.Core;

/// <summary>
/// A program and everything it starts, held in a Windows job object. Windows ends them all when this
/// is disposed, and also when this app ends in any other way, a crash included.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class ProcessJob : IDisposable
{
    private IntPtr _job;

    public Process Process { get; }

    /// <param name="environment">Set on top of this app's own variables; a null value removes one.</param>
    public ProcessJob(string program, IReadOnlyDictionary<string, string?> environment)
    {
        _job = CreateJobObject(IntPtr.Zero, null);
        if (_job == IntPtr.Zero) throw new Win32Exception();
        var limits = new ExtendedLimits { Basic = { LimitFlags = 0x2000 } }; // kill on job close
        if (!SetInformationJobObject(_job, 9, ref limits, Marshal.SizeOf<ExtendedLimits>())) throw Failed();

        var variables = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
            variables[(string)entry.Key] = (string)entry.Value!;
        foreach (var (name, value) in environment)
            if (value is null) variables.Remove(name);
            else variables[name] = value;
        var block = Marshal.StringToHGlobalUni(string.Concat(variables.Select(v => $"{v.Key}={v.Value}\0")));

        var startup = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>() };
        ProcessHandles started;
        try
        {
            // Suspended until it is in the job, so nothing it starts can ever be outside.
            const uint suspended = 0x4, unicode = 0x400, noWindow = 0x08000000;
            if (!CreateProcess(program, new StringBuilder($"\"{program}\""), IntPtr.Zero, IntPtr.Zero, false,
                    suspended | unicode | noWindow, block, Path.GetDirectoryName(program), ref startup, out started))
                throw Failed();
        }
        finally { Marshal.FreeHGlobal(block); }

        try
        {
            if (!AssignProcessToJobObject(_job, started.Process))
            {
                var error = Failed();
                TerminateProcess(started.Process, 1);
                throw error;
            }
            Process = Process.GetProcessById(started.ProcessId);
            _ = Process.SafeHandle; // keep hold of it, so its end can always be seen
            _ = ResumeThread(started.Thread);
        }
        finally
        {
            CloseHandle(started.Thread);
            CloseHandle(started.Process);
        }
    }

    private Win32Exception Failed()
    {
        var error = new Win32Exception();
        Dispose();
        return error;
    }

    public void Dispose()
    {
        var job = Interlocked.Exchange(ref _job, IntPtr.Zero);
        if (job == IntPtr.Zero) return;
        TerminateJobObject(job, 0);
        CloseHandle(job);
        Process?.WaitForExit(5000);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimits
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimits
    {
        public BasicLimits Basic;
        public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount;
        public ulong ReadTransferCount, WriteTransferCount, OtherTransferCount;
        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int Size;
        public string? Reserved, Desktop, Title;
        public int X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute, Flags;
        public short ShowWindow, Reserved2;
        public IntPtr ReservedBytes, StdInput, StdOutput, StdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessHandles
    {
        public IntPtr Process, Thread;
        public int ProcessId, ThreadId;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateJobObject(IntPtr attributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref ExtendedLimits info, int length);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    [DllImport("kernel32.dll")]
    private static extern bool TerminateJobObject(IntPtr job, uint exitCode);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcess(string application, StringBuilder commandLine, IntPtr processAttributes,
        IntPtr threadAttributes, bool inheritHandles, uint flags, IntPtr environment, string? directory,
        ref StartupInfo startup, out ProcessHandles process);

    [DllImport("kernel32.dll")]
    private static extern uint ResumeThread(IntPtr thread);

    [DllImport("kernel32.dll")]
    private static extern bool TerminateProcess(IntPtr process, uint exitCode);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
}
