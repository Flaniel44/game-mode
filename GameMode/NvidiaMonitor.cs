using System.Runtime.InteropServices;

namespace GameMode;

[Flags]
internal enum NvidiaClockReasons : ulong
{
    None = 0,
    GpuIdle = 0x1,
    ApplicationsClocks = 0x2,
    SoftwarePowerCap = 0x4,
    HardwareSlowdown = 0x8,
    SyncBoost = 0x10,
    SoftwareThermal = 0x20,
    HardwareThermal = 0x40,
    HardwarePowerBrake = 0x80,
    DisplayClockSetting = 0x100
}

internal sealed class NvidiaMonitor : IDisposable
{
    private IntPtr _device;
    public bool Available { get; }

    public NvidiaMonitor()
    {
        try
        {
            Available = NvmlInit() == 0 && NvmlGetHandle(0, out _device) == 0;
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
    }

    public NvidiaClockReasons ReadReasons()
    {
        if (!Available) return NvidiaClockReasons.None;
        return NvmlGetReasons(_device, out var reasons) == 0 ? (NvidiaClockReasons)reasons : NvidiaClockReasons.None;
    }

    public NvidiaMetrics ReadMetrics()
    {
        if (!Available) return new(null, null, null, null, null);
        float? temperature = NvmlGetTemperature(_device, 0, out var temp) == 0 ? temp : null;
        float? utilization = NvmlGetUtilization(_device, out var use) == 0 ? use.Gpu : null;
        float? clock = NvmlGetClock(_device, 0, out var clockMhz) == 0 ? clockMhz : null;
        float? power = NvmlGetPower(_device, out var milliwatts) == 0 ? milliwatts / 1000f : null;
        float? memoryUsed = NvmlGetMemory(_device, out var memory) == 0 ? memory.Used / 1048576f : null;
        return new(temperature, utilization, clock, power, memoryUsed);
    }

    public static string Describe(NvidiaClockReasons reasons, bool includeIdle = false)
    {
        var labels = new List<string>();
        if (includeIdle && reasons.HasFlag(NvidiaClockReasons.GpuIdle)) labels.Add("Idle");
        if (reasons.HasFlag(NvidiaClockReasons.ApplicationsClocks)) labels.Add("Application clock setting");
        if (reasons.HasFlag(NvidiaClockReasons.SoftwarePowerCap)) labels.Add("Power limit");
        if (reasons.HasFlag(NvidiaClockReasons.HardwareSlowdown)) labels.Add("Hardware slowdown");
        if (reasons.HasFlag(NvidiaClockReasons.SyncBoost)) labels.Add("Sync boost");
        if (reasons.HasFlag(NvidiaClockReasons.SoftwareThermal)) labels.Add("Software thermal limit");
        if (reasons.HasFlag(NvidiaClockReasons.HardwareThermal)) labels.Add("Hardware thermal limit");
        if (reasons.HasFlag(NvidiaClockReasons.HardwarePowerBrake)) labels.Add("Power brake");
        if (reasons.HasFlag(NvidiaClockReasons.DisplayClockSetting)) labels.Add("Display clock setting");
        return labels.Count == 0 ? "None" : string.Join("; ", labels);
    }

    public void Dispose()
    {
        if (!Available) return;
        try { NvmlShutdown(); } catch { }
    }

    [DllImport("nvml.dll", EntryPoint = "nvmlInit_v2", CallingConvention = CallingConvention.Cdecl)]
    private static extern int NvmlInit();
    [DllImport("nvml.dll", EntryPoint = "nvmlShutdown", CallingConvention = CallingConvention.Cdecl)]
    private static extern int NvmlShutdown();
    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetHandleByIndex_v2", CallingConvention = CallingConvention.Cdecl)]
    private static extern int NvmlGetHandle(uint index, out IntPtr device);
    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetCurrentClocksEventReasons", CallingConvention = CallingConvention.Cdecl)]
    private static extern int NvmlGetReasons(IntPtr device, out ulong reasons);
    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetTemperature", CallingConvention = CallingConvention.Cdecl)]
    private static extern int NvmlGetTemperature(IntPtr device, uint sensorType, out uint temperature);
    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetUtilizationRates", CallingConvention = CallingConvention.Cdecl)]
    private static extern int NvmlGetUtilization(IntPtr device, out NvmlUtilization utilization);
    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetClockInfo", CallingConvention = CallingConvention.Cdecl)]
    private static extern int NvmlGetClock(IntPtr device, uint clockType, out uint clockMhz);
    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetPowerUsage", CallingConvention = CallingConvention.Cdecl)]
    private static extern int NvmlGetPower(IntPtr device, out uint milliwatts);
    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetMemoryInfo", CallingConvention = CallingConvention.Cdecl)]
    private static extern int NvmlGetMemory(IntPtr device, out NvmlMemory memory);

    [StructLayout(LayoutKind.Sequential)]
    private struct NvmlUtilization { public uint Gpu; public uint Memory; }
    [StructLayout(LayoutKind.Sequential)]
    private struct NvmlMemory { public ulong Total; public ulong Free; public ulong Used; }
}

internal sealed record NvidiaMetrics(float? Temperature, float? Utilization, float? Clock, float? Power, float? MemoryUsedMb);
