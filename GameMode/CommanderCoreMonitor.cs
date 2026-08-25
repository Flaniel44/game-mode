using HidSharp;

namespace GameMode;

internal sealed class CommanderCoreMonitor : IDisposable
{
    private const int VendorId = 0x1b1c, ProductId = 0x0c1c;
    private readonly object _sync = new();
    private CommanderCoreMetrics _cached = new(null, null, [], "Not sampled");
    private DateTime _lastRead = DateTime.MinValue;

    public static string DescribeInterfaces()
    {
        var devices = DeviceList.Local.GetHidDevices(VendorId, ProductId).ToArray();
        if (devices.Length == 0) return "No Commander Core HID interfaces found.";
        return string.Join(Environment.NewLine, devices.Select((device, index) =>
            $"[{index}] Path={device.DevicePath}; Input={device.GetMaxInputReportLength()}; Output={device.GetMaxOutputReportLength()}; Feature={device.GetMaxFeatureReportLength()}"));
    }

    public static string ProbeFirmware()
    {
        var device = FindControlInterface() ?? throw new InvalidOperationException("Commander Core control interface not found.");
        using var stream = device.Open();
        stream.ReadTimeout = 1500; stream.WriteTimeout = 1500;
        var output = new byte[device.GetMaxOutputReportLength()];
        output[1] = 0x08; output[2] = 0x02; output[3] = 0x13;
        stream.Write(output);
        var input = new byte[device.GetMaxInputReportLength()];
        var count = stream.Read(input, 0, input.Length);
        return $"Bytes={count}; Raw={Convert.ToHexString(input.AsSpan(0, Math.Min(count, 24)))}";
    }

    private static HidDevice? FindControlInterface() => DeviceList.Local.GetHidDevices(VendorId, ProductId)
        .FirstOrDefault(device => device.DevicePath.Contains("mi_00", StringComparison.OrdinalIgnoreCase) && device.GetMaxOutputReportLength() >= 97);

    public CommanderCoreMetrics Read()
    {
        lock (_sync)
        {
            if (DateTime.UtcNow - _lastRead < TimeSpan.FromSeconds(5)) return _cached;
            _lastRead = DateTime.UtcNow;
            try
            {
                var device = FindControlInterface() ?? throw new InvalidOperationException("Commander Core not found");
                using var stream = device.Open(); stream.ReadTimeout = 1500; stream.WriteTimeout = 1500;
                Send(stream, device, [0x01, 0x03, 0x00, 0x02]);
                try
                {
                    var speeds = ReadData(stream, device, [0x17], [0x06, 0x00]);
                    var temps = ReadData(stream, device, [0x21], [0x10, 0x00]);
                    var count = speeds[0]; var pump = count > 0 ? UInt16(speeds, 1) : (float?)null;
                    var fans = new List<float>();
                    for (var i = 1; i < count && 1 + i * 2 + 1 < speeds.Length; i++) fans.Add(UInt16(speeds, 1 + i * 2));
                    float? coolant = temps.Length >= 4 && temps[0] > 0 && temps[1] == 0 ? UInt16(temps, 2) / 10f : null;
                    _cached = new(coolant, pump, fans, null);
                }
                finally { try { Send(stream, device, [0x01, 0x03, 0x00, 0x01]); } catch { } }
            }
            catch (Exception ex) { _cached = new(null, null, [], ex.Message); }
            return _cached;
        }
    }

    private static byte[] ReadData(HidStream stream, HidDevice device, byte[] mode, byte[] expectedType)
    {
        Send(stream, device, [0x0d, 0x00], mode);
        try
        {
            var first = Send(stream, device, [0x08, 0x00, 0x01]);
            var more = Send(stream, device, [0x08, 0x00, 0x02]);
            var final = Send(stream, device, [0x08, 0x00, 0x03]);
            if (!first.AsSpan(3, 2).SequenceEqual(expectedType)) throw new InvalidDataException("Commander Core returned an unexpected data type.");
            return first[5..].Concat(more[3..]).Concat(final[3..]).ToArray();
        }
        finally { Send(stream, device, [0x05, 0x01, 0x00]); }
    }

    private static byte[] Send(HidStream stream, HidDevice device, byte[] command, byte[]? data = null)
    {
        var output = new byte[device.GetMaxOutputReportLength()]; output[1] = 0x08;
        command.CopyTo(output, 2); data?.CopyTo(output, 2 + command.Length); stream.Write(output);
        var input = new byte[device.GetMaxInputReportLength()]; var count = stream.Read(input, 0, input.Length);
        var normalized = input.AsSpan(count == 97 ? 1 : 0, Math.Min(96, count - (count == 97 ? 1 : 0))).ToArray();
        if (normalized.Length < 2 || normalized[1] != command[0]) throw new InvalidDataException("Commander Core response did not match the request.");
        return normalized;
    }

    private static ushort UInt16(byte[] data, int offset) => (ushort)(data[offset] | data[offset + 1] << 8);

    public void Dispose() { }
}

internal sealed record CommanderCoreMetrics(float? CoolantTemp, float? PumpRpm, IReadOnlyList<float> FanRpms, string? Error);
