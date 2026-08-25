using System.Globalization;
using System.Runtime.InteropServices;

namespace GameMode;

internal sealed class ThermalHistory : IDisposable
{
    public static readonly string LogFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GameMode", "logs");

    private StreamWriter? _writer;
    private SessionAggregate? _aggregate;
    public string? CurrentPath { get; private set; }

    public void Start(string? presetName = null)
    {
        if (_writer is not null) return;
        Directory.CreateDirectory(LogFolder);
        CurrentPath = Path.Combine(LogFolder, $"session-{DateTime.Now:yyyyMMdd-HHmmss}.csv");
        _writer = new StreamWriter(new FileStream(CurrentPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read), new System.Text.UTF8Encoding(false))
        {
            AutoFlush = true
        };
        _aggregate = new SessionAggregate(DateTimeOffset.Now, presetName ?? "Normal");
        _writer.WriteLine("timestamp,cpu_temp_c,gpu_temp_c,coolant_temp_c,pump_rpm,cpu_load_pct,gpu_load_pct,cpu_clock_mhz,gpu_clock_mhz,cpu_power_w,gpu_power_w,ram_used_mb,vram_used_mb,nvidia_clock_reasons,cpu_thermal_risk,gpu_thermal_risk");
    }

    public void Observe(ThermalSnapshot value) => _aggregate?.Add(value);

    public void Write(ThermalSnapshot value)
    {
        if (_writer is null) return;
        _writer.WriteLine(string.Join(',',
            DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture),
            Number(value.CpuTemp), Number(value.GpuTemp), Number(value.CoolantTemp), Number(value.PumpRpm),
            Number(value.CpuLoad), Number(value.GpuLoad),
            Number(value.CpuClock), Number(value.GpuClock), Number(value.CpuPower), Number(value.GpuPower),
            Number(value.RamUsedMb), Number(value.VramUsedMb),
            Csv(NvidiaMonitor.Describe(value.NvidiaReasons, true)),
            value.CpuThrottleRisk ? "1" : "0", value.GpuThrottleRisk ? "1" : "0"));
    }

    public static string MarkSlowdown()
    {
        Directory.CreateDirectory(LogFolder);
        var path = Path.Combine(LogFolder, $"slowdown-{DateTime.Now:yyyyMMdd-HHmmss}.csv");
        var first = CaptureProcesses();
        Thread.Sleep(1000);
        var second = CaptureProcesses();
        var elapsed = Math.Max(0.001, (second.Timestamp - first.Timestamp).TotalSeconds);

        using var writer = new StreamWriter(path, false, new System.Text.UTF8Encoding(false));
        writer.WriteLine("process,id,cpu_pct,working_set_mb,read_mb_per_sec,write_mb_per_sec,path");
        foreach (var item in second.Items
                     .Select(p => new { Process = p, Previous = first.Items.FirstOrDefault(x => x.Id == p.Id) })
                     .Select(x => new
                     {
                         x.Process,
                         x.Previous,
                         Cpu = x.Previous is null ? 0 : Math.Max(0, (x.Process.CpuSeconds - x.Previous.CpuSeconds) / elapsed * 100 / Environment.ProcessorCount)
                     })
                     .OrderByDescending(x => x.Cpu)
                     .ThenByDescending(x => x.Process.WorkingSet)
                     .Take(60))
        {
            writer.WriteLine(string.Join(',', Csv(item.Process.Name), item.Process.Id,
                item.Cpu.ToString("0.0", CultureInfo.InvariantCulture),
                (item.Process.WorkingSet / 1048576d).ToString("0.0", CultureInfo.InvariantCulture),
                ((item.Process.ReadBytes - (item.Previous?.ReadBytes ?? item.Process.ReadBytes)) / 1048576d / elapsed).ToString("0.0", CultureInfo.InvariantCulture),
                ((item.Process.WriteBytes - (item.Previous?.WriteBytes ?? item.Process.WriteBytes)) / 1048576d / elapsed).ToString("0.0", CultureInfo.InvariantCulture),
                Csv(item.Process.Path)));
        }
        return path;
    }

    private static ProcessCapture CaptureProcesses()
    {
        var items = new List<ProcessItem>();
        foreach (var process in System.Diagnostics.Process.GetProcesses())
        {
            try
            {
                GetProcessIoCounters(process.Handle, out var io);
                items.Add(new(process.ProcessName, process.Id, process.TotalProcessorTime.TotalSeconds,
                    process.WorkingSet64, process.MainModule?.FileName ?? string.Empty,
                    (long)io.ReadTransferCount, (long)io.WriteTransferCount));
            }
            catch { }
            finally { process.Dispose(); }
        }
        return new(DateTimeOffset.Now, items);
    }

    private static string Csv(string value) => $"\"{value.Replace("\"", "\"\"")}\"";
    private sealed record ProcessCapture(DateTimeOffset Timestamp, List<ProcessItem> Items);
    private sealed record ProcessItem(string Name, int Id, double CpuSeconds, long WorkingSet, string Path, long ReadBytes, long WriteBytes);

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount;
        public ulong ReadTransferCount, WriteTransferCount, OtherTransferCount;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessIoCounters(IntPtr processHandle, out IoCounters counters);

    public void Stop()
    {
        var summaryPath = CurrentPath is null ? null : Path.ChangeExtension(CurrentPath, ".summary.txt");
        _writer?.Dispose();
        if (summaryPath is not null && _aggregate is not null)
            File.WriteAllText(summaryPath, _aggregate.Render(DateTimeOffset.Now));
        _writer = null;
        _aggregate = null;
        CurrentPath = null;
    }

    private static string Number(float? value) => value?.ToString("0.0", CultureInfo.InvariantCulture) ?? string.Empty;
    public void Dispose() => Stop();

    private sealed class SessionAggregate(DateTimeOffset started, string preset)
    {
        private int _samples;
        private readonly Metric _cpuTemp = new(), _gpuTemp = new(), _coolant = new(), _pump = new();
        private readonly Metric _cpuLoad = new(), _gpuLoad = new(), _cpuClock = new(), _gpuClock = new();
        private readonly Metric _cpuPower = new(), _gpuPower = new();
        private readonly Metric _ram = new(), _vram = new();
        private readonly Dictionary<NvidiaClockReasons, int> _reasonSamples = [];
        private int _cpuRiskSamples, _gpuRiskSamples;

        public void Add(ThermalSnapshot value)
        {
            _samples++;
            _cpuTemp.Add(value.CpuTemp); _gpuTemp.Add(value.GpuTemp); _coolant.Add(value.CoolantTemp); _pump.Add(value.PumpRpm);
            _cpuLoad.Add(value.CpuLoad); _gpuLoad.Add(value.GpuLoad); _cpuClock.Add(value.CpuClock); _gpuClock.Add(value.GpuClock);
            _cpuPower.Add(value.CpuPower); _gpuPower.Add(value.GpuPower);
            _ram.Add(value.RamUsedMb); _vram.Add(value.VramUsedMb);
            if (value.CpuThrottleRisk) _cpuRiskSamples++;
            if (value.GpuThrottleRisk) _gpuRiskSamples++;
            foreach (var reason in Enum.GetValues<NvidiaClockReasons>().Where(r => r != NvidiaClockReasons.None && value.NvidiaReasons.HasFlag(r)))
                _reasonSamples[reason] = _reasonSamples.GetValueOrDefault(reason) + 1;
        }

        public string Render(DateTimeOffset ended)
        {
            var lines = new List<string>
            {
                "Game Mode session summary",
                $"Preset: {preset}",
                $"Started: {started:O}",
                $"Ended: {ended:O}",
                $"Duration: {ended - started:g}",
                $"Samples: {_samples} (approximately one every two seconds)", "",
                _cpuTemp.Line("CPU temperature", "°C"), _gpuTemp.Line("GPU temperature", "°C"),
                _coolant.Line("Coolant temperature", "°C"), _pump.Line("Pump speed", " RPM"),
                _cpuLoad.Line("CPU load", "%"), _gpuLoad.Line("GPU load", "%"),
                _cpuClock.Line("CPU clock", " MHz"), _gpuClock.Line("GPU clock", " MHz"),
                _cpuPower.Line("CPU power", " W"), _gpuPower.Line("GPU power", " W"), "",
                _ram.Line("RAM used", " MB"), _vram.Line("VRAM used", " MB"), "",
                $"CPU thermal-risk samples: {_cpuRiskSamples}",
                $"GPU thermal/throttle samples: {_gpuRiskSamples}",
                "NVIDIA clock-event samples:"
            };
            if (_reasonSamples.Count == 0) lines.Add("  None reported");
            foreach (var pair in _reasonSamples.OrderByDescending(x => x.Value))
                lines.Add($"  {NvidiaMonitor.Describe(pair.Key, true)}: {pair.Value} (~{pair.Value * 2}s)");
            lines.Add(Conclusion());
            return string.Join(Environment.NewLine, lines);
        }

        private string Conclusion()
        {
            if (_samples == 0) return "Conclusion: insufficient data.";
            var gpuBound = _gpuLoad.Count > 0 && _gpuLoad.Average >= 90;
            var thermal = _reasonSamples.GetValueOrDefault(NvidiaClockReasons.SoftwareThermal) + _reasonSamples.GetValueOrDefault(NvidiaClockReasons.HardwareThermal);
            var power = _reasonSamples.GetValueOrDefault(NvidiaClockReasons.SoftwarePowerCap);
            if (thermal > 0) return "Conclusion: NVIDIA reported thermal limiting during this session.";
            if (gpuBound) return "Conclusion: predominantly GPU-bound; high GPU utilization is expected.";
            if (power > _samples / 5) return "Conclusion: NVIDIA power limiting was frequent; compare performance before raising power limits.";
            return "Conclusion: no sustained GPU thermal limit detected; use slowdown snapshots for intermittent hitches.";
        }
    }

    private sealed class Metric
    {
        private double _sum;
        private int _count;
        private float _min = float.MaxValue, _max = float.MinValue;
        public int Count => _count;
        public double Average => _count == 0 ? 0 : _sum / _count;
        public void Add(float? value)
        {
            if (!value.HasValue) return;
            _sum += value.Value; _count++;
            _min = Math.Min(_min, value.Value); _max = Math.Max(_max, value.Value);
        }
        public string Line(string name, string unit) => _count == 0
            ? $"{name}: not exposed"
            : $"{name}: avg {_sum / _count:0.0}{unit}, min {_min:0.0}{unit}, max {_max:0.0}{unit}";
    }
}
