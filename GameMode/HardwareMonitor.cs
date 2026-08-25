using System.Runtime.InteropServices;

namespace GameMode;

internal sealed record ThermalSnapshot(
    float? CpuTemp, float? GpuTemp, float? CpuLoad, float? GpuLoad,
    float? CpuClock, float? GpuClock, float? CpuPower, float? GpuPower,
    float? CoolantTemp, float? PumpRpm, float? RamUsedMb, float? VramUsedMb, NvidiaClockReasons NvidiaReasons,
    bool CpuThrottleRisk, bool GpuThrottleRisk);

internal sealed class HardwareMonitor : IDisposable
{
    private readonly NvidiaMonitor _nvidia = new();
    private readonly CommanderCoreMonitor _commander = new();
    private ulong _previousIdle, _previousKernel, _previousUser;

    public HardwareMonitor() => ReadCpuLoad();

    public ThermalSnapshot Read(bool readCommander = false)
    {
        var gpu = _nvidia.ReadMetrics();
        var cooling = readCommander ? _commander.Read() : new CommanderCoreMetrics(null, null, [], "Disabled while iCUE may own the device");
        var reasons = _nvidia.ReadReasons();
        var gpuThermal = reasons.HasFlag(NvidiaClockReasons.SoftwareThermal) ||
                         reasons.HasFlag(NvidiaClockReasons.HardwareThermal);
        return new(null, gpu.Temperature, ReadCpuLoad(), gpu.Utilization,
            null, gpu.Clock, null, gpu.Power, cooling.CoolantTemp, cooling.PumpRpm, ReadRamUsedMb(), gpu.MemoryUsedMb, reasons, false, gpuThermal);
    }

    public string SensorInventory() => string.Join(Environment.NewLine,
        $"Safe user-mode sensor inventory generated {DateTimeOffset.Now:O}",
        "CPU temperature: unavailable without a trusted vendor interface",
        "Coolant temperature: unavailable without a Corsair interface",
        "Pump RPM: unavailable without a Corsair interface",
        $"NVIDIA NVML: {(_nvidia.Available ? "available" : "unavailable")}");

    private float? ReadCpuLoad()
    {
        if (!GetSystemTimes(out var idle, out var kernel, out var user)) return null;
        var idleValue = ToUInt64(idle); var kernelValue = ToUInt64(kernel); var userValue = ToUInt64(user);
        var idleDelta = idleValue - _previousIdle;
        var totalDelta = kernelValue - _previousKernel + userValue - _previousUser;
        _previousIdle = idleValue; _previousKernel = kernelValue; _previousUser = userValue;
        return totalDelta == 0 ? 0 : (float)(100d * (totalDelta - idleDelta) / totalDelta);
    }

    private static ulong ToUInt64(FileTime value) => ((ulong)value.High << 32) | value.Low;
    private static float? ReadRamUsedMb()
    {
        var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        return GlobalMemoryStatusEx(ref status) ? (status.TotalPhysical - status.AvailablePhysical) / 1048576f : null;
    }
    public void Dispose() { _commander.Dispose(); _nvidia.Dispose(); }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime { public uint Low; public uint High; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile, TotalVirtual, AvailableVirtual, AvailableExtendedVirtual;
    }
    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out FileTime idle, out FileTime kernel, out FileTime user);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
}
