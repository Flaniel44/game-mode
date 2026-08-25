using System.Diagnostics;
using System.ComponentModel;
using Microsoft.Win32;

namespace GameMode;

internal sealed class SystemActions
{
    private const string HighPerformance = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";
    private const string Balanced = "381b4222-f694-41f0-9685-ff5bb260df2e";

    public static readonly AppRule[] Rules =
    [
        new() { Name = "Docker Desktop + WSL", ProcessNames = ["Docker Desktop", "com.docker.backend", "com.docker.build"], Enabled = true, RequiresWslShutdown = true },
        new() { Name = "Corsair iCUE + updater (lights/UI only)", ProcessNames = ["iCUE"], ServiceNames = ["iCUEUpdateService"], Enabled = true },
        new() { Name = "LocalSend", ProcessNames = ["localsend_app"], Enabled = true },
        new() { Name = "Adobe sync + updater", ProcessNames = ["AdobeCollabSync"], ServiceNames = ["AdobeARMservice"], Enabled = true },
        new() { Name = "EA background app", ProcessNames = ["EADesktop", "EABackgroundService"], Enabled = true },
        new() { Name = "BlueBubbles", ProcessNames = ["bluebubbles_app"], Enabled = true },
        new() { Name = "Parsec (uncheck when remote access is needed)", ProcessNames = ["parsecd", "parsec"], ServiceNames = ["Parsec"], Enabled = true },
        new() { Name = "Meta/Oculus VR (uncheck for a VR session)", ProcessNames = ["OVRServer_x64", "RemoteDesktopCompanion", "MQRDCrashpadHandler"], ServiceNames = ["OVRService"], Enabled = true, RestartProcess = false },
        new() { Name = "Claude Cowork VM", ProcessNames = [], ServiceNames = ["CoworkVMService"], Enabled = true },
        new() { Name = "Apple device helpers", ProcessNames = ["AppleMobileDeviceProcess", "AppleMobileDeviceLauncher"], Enabled = true, RestartProcess = false },
        new() { Name = "Microsoft Edge Game Assist", ProcessNames = ["EdgeGameAssist"], Enabled = true },
        new() { Name = "Logitech G Hub (uncheck when using wheel)", ProcessNames = ["lghub", "lghub_agent", "lghub_system_tray"], ServiceNames = ["LGHUBUpdaterService", "logi_lamparray_service"], Enabled = true }
    ];

    public static void RefreshAvailability()
    {
        foreach (var rule in Rules)
        {
            var processFound = rule.ProcessNames.Any(name =>
            {
                Process[] processes = [];
                try { processes = Process.GetProcessesByName(name); return processes.Length > 0; }
                catch { return false; }
                finally { foreach (var process in processes) process.Dispose(); }
            });
            var serviceFound = rule.ServiceNames.Any(ServiceExists);
            var wslAvailable = rule.RequiresWslShutdown && File.Exists(Path.Combine(Environment.SystemDirectory, "wsl.exe"));
            rule.Available = processFound || serviceFound || wslAvailable;
        }
    }

    private static bool ServiceExists(string serviceName)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{serviceName}");
            return key is not null;
        }
        catch { return false; }
    }

    public async Task<(SessionState State, List<string> Messages)> EnableAsync(IEnumerable<AppRule> selected, string presetName)
    {
        var selectedRules = selected.ToArray();
        var state = new SessionState { Active = true, PresetName = presetName, StartedAt = DateTimeOffset.Now, SelectedRuleNames = selectedRules.Select(x => x.Name).ToList() };
        var messages = new List<string>();
        CaptureAndEnableWindowsGameMode(state, messages);
        StateStore.Save(state);

        if (await RunAsync("powercfg.exe", $"/setactive {HighPerformance}") != 0)
        {
            messages.Add("FAILED: Could not activate the High Performance power plan; rolling back.");
            await RestoreAsync(state);
            return (StateStore.Load(), messages);
        }
        messages.Add("OK: High Performance power plan activated.");

        foreach (var rule in selectedRules)
        {
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var processName in rule.ProcessNames)
            {
                foreach (var process in Process.GetProcessesByName(processName))
                {
                    try
                    {
                        if (rule.RestartProcess)
                        {
                            try
                            {
                                var path = process.MainModule?.FileName;
                                if (!string.IsNullOrWhiteSpace(path)) paths.Add(path);
                            }
                            catch (Win32Exception ex) when (ex.NativeErrorCode is 5 or 299) { }
                        }
                        if (process.MainWindowHandle != IntPtr.Zero)
                        {
                            process.CloseMainWindow();
                            await Task.Run(() => process.WaitForExit(3000));
                        }
                        if (!process.HasExited)
                        {
                            try { process.Kill(true); }
                            catch (Win32Exception ex) when (ex.NativeErrorCode == 299) { process.Kill(false); }
                        }
                        messages.Add($"OK: Stopped {processName}.");
                    }
                    catch (Exception ex) { messages.Add($"{rule.Name}: {ex.Message}"); }
                    finally { process.Dispose(); }
                }
            }

            var restartPath = paths
                .OrderBy(path => string.Equals(Path.GetFileNameWithoutExtension(path), rule.ProcessNames[0], StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(path => path.Length)
                .FirstOrDefault();
            if (restartPath is not null && rule.RestartProcess)
                state.StoppedApps.Add(new StoppedApp { RuleName = rule.Name, ExecutablePath = restartPath });

            if (rule.RequiresWslShutdown)
            {
                var exitCode = await RunAsync("wsl.exe", "--shutdown");
                messages.Add(exitCode == 0 ? "OK: WSL shutdown requested." : "WSL is unavailable or could not be shut down.");
            }

            foreach (var serviceName in rule.ServiceNames)
            {
                if (!await IsServiceRunningAsync(serviceName)) continue;
                if (await RunAsync("sc.exe", $"stop \"{serviceName}\"") == 0 && await WaitForServiceStateAsync(serviceName, false))
                {
                    state.StoppedServices.Add(serviceName);
                    messages.Add($"OK: Service {serviceName} stopped.");
                }
                else
                    messages.Add($"Could not stop service {serviceName}.");
            }

            StateStore.Save(state);
        }

        return (state, messages);
    }

    public async Task<List<string>> RestoreAsync(SessionState state)
    {
        var messages = new List<string>();
        RestoreWindowsGameMode(state, messages);
        if (await RunAsync("powercfg.exe", $"/setactive {Balanced}") != 0)
            messages.Add("Could not activate the Balanced power plan.");
        else messages.Add("OK: Balanced power plan activated.");

        foreach (var serviceName in state.StoppedServices.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (await RunAsync("sc.exe", $"start \"{serviceName}\"") != 0 || !await WaitForServiceStateAsync(serviceName, true))
                messages.Add($"Could not restart service {serviceName}.");
            else messages.Add($"OK: Service {serviceName} restarted.");
        }

        foreach (var app in state.StoppedApps.DistinctBy(x => x.ExecutablePath, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                if (File.Exists(app.ExecutablePath))
                {
                    Process.Start(new ProcessStartInfo(app.ExecutablePath) { UseShellExecute = true });
                    messages.Add($"OK: Restarted {app.RuleName}.");
                }
            }
            catch (Exception ex) { messages.Add($"Could not restart {app.RuleName}: {ex.Message}"); }
        }


        state.Active = false;
        state.StoppedApps.Clear();
        state.StoppedServices.Clear();
        StateStore.Save(state);
        return messages;
    }

    public async Task<bool> EnsureBalancedAsync() =>
        await RunAsync("powercfg.exe", $"/setactive {Balanced}") == 0;

    public static async Task<string> GetActivePowerPlanAsync()
    {
        var output = await CaptureAsync("powercfg.exe", "/getactivescheme");
        if (output.Contains("High performance", StringComparison.OrdinalIgnoreCase)) return "High Performance";
        if (output.Contains("Balanced", StringComparison.OrdinalIgnoreCase)) return "Balanced";
        var open = output.IndexOf('('); var close = output.IndexOf(')', open + 1);
        return open >= 0 && close > open ? output[(open + 1)..close] : "Unknown";
    }

    private static void CaptureAndEnableWindowsGameMode(SessionState state, List<string> messages)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\GameBar", true);
            var gameMode = key.GetValue("AutoGameModeEnabled");
            var allowGameMode = key.GetValue("AllowAutoGameMode");
            state.GameModeValueExisted = gameMode is not null;
            state.PreviousGameModeValue = gameMode is null ? null : Convert.ToInt32(gameMode);
            state.AllowGameModeValueExisted = allowGameMode is not null;
            state.PreviousAllowGameModeValue = allowGameMode is null ? null : Convert.ToInt32(allowGameMode);
            key.SetValue("AutoGameModeEnabled", 1, RegistryValueKind.DWord);
            key.SetValue("AllowAutoGameMode", 1, RegistryValueKind.DWord);
        }
        catch (Exception ex) { messages.Add($"Could not enable Windows Game Mode: {ex.Message}"); }
    }

    private static void RestoreWindowsGameMode(SessionState state, List<string> messages)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\GameBar", true);
            RestoreRegistryValue(key, "AutoGameModeEnabled", state.GameModeValueExisted, state.PreviousGameModeValue);
            RestoreRegistryValue(key, "AllowAutoGameMode", state.AllowGameModeValueExisted, state.PreviousAllowGameModeValue);
        }
        catch (Exception ex) { messages.Add($"Could not restore Windows Game Mode: {ex.Message}"); }
    }

    private static void RestoreRegistryValue(RegistryKey key, string name, bool existed, int? previous)
    {
        if (existed && previous.HasValue) key.SetValue(name, previous.Value, RegistryValueKind.DWord);
        else key.DeleteValue(name, false);
    }

    private static async Task<int> RunAsync(string file, string arguments)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(file, arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true
            });
            if (process is null) return -1;
            await process.WaitForExitAsync();
            return process.ExitCode;
        }
        catch (Win32Exception) { return -1; }
        catch (FileNotFoundException) { return -1; }
    }

    private static async Task<string> CaptureAsync(string file, string arguments)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(file, arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true
            });
            if (process is null) return string.Empty;
            var output = await process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync();
            return output;
        }
        catch (Win32Exception) { return string.Empty; }
        catch (FileNotFoundException) { return string.Empty; }
    }

    private static async Task<bool> IsServiceRunningAsync(string serviceName)
    {
        var output = await CaptureAsync("sc.exe", $"query \"{serviceName}\"");
        return output.Contains("RUNNING", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<bool> WaitForServiceStateAsync(string serviceName, bool running)
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            if (await IsServiceRunningAsync(serviceName) == running) return true;
            await Task.Delay(250);
        }
        return false;
    }

}
