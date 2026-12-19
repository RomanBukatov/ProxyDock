using System.ComponentModel;
using System.Runtime.InteropServices;

// Keep the non-inheritable job handle open for this process's lifetime. Windows
// closes it on termination, taking the engine and dynamic guard down together.
internal static class Job
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Limits
    {
        public long PerProcessTime, PerJobTime;
        public uint Flags;
        public nuint MinWorkingSet, MaxWorkingSet;
        public uint ActiveProcesses;
        public nuint Affinity;
        public uint Priority, Scheduling;
        public ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes;
        public nuint ProcessMemory, JobMemory, PeakProcess, PeakJob;
    }

    [DllImport("kernel32", SetLastError = true)]
    static extern nint CreateJobObjectW(nint attributes, nint name);
    [DllImport("kernel32", SetLastError = true)]
    static extern bool SetInformationJobObject(nint job, int type, ref Limits limits, int size);
    [DllImport("kernel32", SetLastError = true)]
    static extern bool AssignProcessToJobObject(nint job, nint process);

    public static void Attach()
    {
        var job = CreateJobObjectW(0, 0);
        var limits = new Limits { Flags = 0x2000 }; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
        if (job == 0 || !SetInformationJobObject(job, 9, ref limits, Marshal.SizeOf<Limits>()) ||
            !AssignProcessToJobObject(job, -1))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }
}
