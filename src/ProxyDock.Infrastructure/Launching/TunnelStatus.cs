using System.Runtime.InteropServices;
using ProxyDock.Core.Services;

namespace ProxyDock.Infrastructure.Launching;

public enum TunnelState { Off, StartingOrStopping, Direct, Protected, Blocked, Unknown }

public static class TunnelStatus
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenEventW(uint access, bool inherit, string name);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenMutexW(uint access, bool inherit, string name);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
    [DllImport("fwpuclnt.dll")] private static extern uint FwpmEngineOpen0(IntPtr server, uint auth,
        IntPtr identity, IntPtr session, out IntPtr engine);
    [DllImport("fwpuclnt.dll")] private static extern uint FwpmProviderGetByKey0(IntPtr engine, ref Guid key, out IntPtr provider);
    [DllImport("fwpuclnt.dll")] private static extern void FwpmFreeMemory0(ref IntPtr p);
    [DllImport("fwpuclnt.dll")] private static extern uint FwpmEngineClose0(IntPtr engine);

    private static bool Present(IntPtr handle)
    {
        if (handle == IntPtr.Zero) return Marshal.GetLastWin32Error() == 5;
        CloseHandle(handle);
        return true;
    }

    public static bool HostRunning => Present(OpenMutexW(0x100000, false, TunnelPolicy.HostMutex));

    // Read-only status. The UI never opens a filter transaction or a privileged session.
    public static TunnelState Read()
    {
        if (FwpmEngineOpen0(IntPtr.Zero, 10, IntPtr.Zero, IntPtr.Zero, out var engine) != 0)
            return TunnelState.Unknown;
        try
        {
            var key = new Guid("bb57ac3e-1c08-49c7-9666-267840c27da7");
            var result = FwpmProviderGetByKey0(engine, ref key, out var provider);
            if (provider != IntPtr.Zero) FwpmFreeMemory0(ref provider);
            if (result is not (0 or 0x80320005)) return TunnelState.Unknown;
            return Classify(HostRunning, Present(OpenEventW(0x100000, false, TunnelPolicy.ReadyEvent)), result == 0);
        }
        finally { FwpmEngineClose0(engine); }
    }

    internal static TunnelState Classify(bool host, bool ready, bool filters) =>
        !host ? (filters ? TunnelState.Blocked : TunnelState.Off) :
        !ready ? TunnelState.StartingOrStopping :
        filters ? TunnelState.Protected : TunnelState.Direct;
}
