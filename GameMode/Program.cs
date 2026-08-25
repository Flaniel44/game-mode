namespace GameMode;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Length == 2 && args[0].Equals("--elevated-request", StringComparison.OrdinalIgnoreCase))
        {
            RunElevatedRequest(args[1]).GetAwaiter().GetResult();
            return;
        }
        if (args.Contains("--nvml-test", StringComparer.OrdinalIgnoreCase))
        {
            using var nvidia = new NvidiaMonitor();
            Console.WriteLine(nvidia.Available
                ? $"NVML available; current reasons: {NvidiaMonitor.Describe(nvidia.ReadReasons(), true)}"
                : "NVML unavailable");
            return;
        }
        if (args.Contains("--commander-list", StringComparer.OrdinalIgnoreCase))
        {
            Console.WriteLine(CommanderCoreMonitor.DescribeInterfaces());
            return;
        }
        if (args.Contains("--commander-firmware", StringComparer.OrdinalIgnoreCase))
        {
            try { Console.WriteLine(CommanderCoreMonitor.ProbeFirmware()); }
            catch (Exception ex) { Console.WriteLine($"Commander Core probe failed: {ex.Message}"); }
            return;
        }
        if (args.Contains("--commander-status", StringComparer.OrdinalIgnoreCase))
        {
            using var commander = new CommanderCoreMonitor(); var status = commander.Read();
            Console.WriteLine(status.Error is null
                ? $"Coolant={status.CoolantTemp:0.0}C; Pump={status.PumpRpm:0}RPM; Fans={string.Join(',', status.FanRpms.Select(x => x.ToString("0")))}"
                : $"Commander Core status failed: {status.Error}");
            return;
        }
        using var mutex = new Mutex(true, "Local\\GameMode.SingleInstance", out var firstInstance);
        if (!firstInstance)
        {
            MessageBox.Show("Game Mode is already running in the notification area.", "Game Mode", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
    }

    private static async Task RunElevatedRequest(string requestPath)
    {
        ElevatedRequest? request = null;
        try
        {
            request = System.Text.Json.JsonSerializer.Deserialize<ElevatedRequest>(await File.ReadAllTextAsync(requestPath));
            if (request is null) throw new InvalidDataException("Invalid elevation request.");
            var actions = new SystemActions();
            ElevatedResult result;
            if (request.Operation.Equals("enable", StringComparison.OrdinalIgnoreCase))
            {
                var selected = SystemActions.Rules.Where(r => request.SelectedRuleNames.Contains(r.Name, StringComparer.OrdinalIgnoreCase));
                var operation = await actions.EnableAsync(selected, request.PresetName);
                result = new ElevatedResult { Success = operation.State.Active, Messages = operation.Messages };
            }
            else
            {
                var messages = await actions.RestoreAsync(StateStore.Load());
                result = new ElevatedResult { Success = !StateStore.Load().Active, Messages = messages };
            }
            await File.WriteAllTextAsync(request.ResultPath, System.Text.Json.JsonSerializer.Serialize(result));
        }
        catch (Exception ex)
        {
            if (request is not null)
                await File.WriteAllTextAsync(request.ResultPath, System.Text.Json.JsonSerializer.Serialize(new ElevatedResult { Success = false, Messages = [ex.Message] }));
        }
    }
}
