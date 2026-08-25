using System.Diagnostics;
using System.Text.Json;

namespace GameMode;

internal sealed class MainForm : Form
{
    private readonly NotifyIcon _tray;
    private readonly ToolStripMenuItem _trayStatus = new() { Enabled = false };
    private readonly ToolStripMenuItem _trayVersion = new() { Enabled = false };
    private readonly ToolStripMenuItem _trayPreset = new() { Enabled = false };
    private readonly ToolStripMenuItem _trayToggle = new();
    private readonly Label _state = new(), _sensors = new();
    private readonly ComboBox _preset = new();
    private readonly CheckedListBox _rules = new();
    private readonly Button _toggle = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 2000 };
    private readonly HardwareMonitor _hardware = new();
    private readonly ThermalHistory _history = new();
    private readonly AppSettings _settings = SettingsStore.Load();
    private SessionState _session = StateStore.Load();
    private string _currentPreset = "Normal", _powerPlan = "Unknown";
    private int _csvTick;
    private bool _busy, _gpuAlerted, _loadingPreset;
    private bool _coolantAlerted, _pumpAlerted;
    private int _lowPumpSamples;

    public MainForm()
    {
        Text = $"Game Mode {Application.ProductVersion.Split('+')[0]}";
        Width = 660; Height = 720; MinimumSize = new Size(600, 620);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 10); BackColor = Color.FromArgb(18, 20, 25); ForeColor = Color.WhiteSmoke;
        Icon = SystemIcons.Shield;
        _tray = new NotifyIcon { Icon = Icon, Visible = true, ContextMenuStrip = BuildTrayMenu() };
        _tray.DoubleClick += (_, _) => ShowWindow();
        BuildLayout();
        Load += OnLoaded;
        FormClosing += OnClosing;
        Resize += (_, _) => { if (WindowState == FormWindowState.Minimized) Hide(); };
        _timer.Tick += async (_, _) => await PollAsync();
        _timer.Start();
    }

    private void BuildLayout()
    {
        SystemActions.RefreshAvailability();
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(24), RowCount = 8, ColumnCount = 1 };
        for (var i = 0; i < 5; i++) root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize)); root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.Controls.Add(new Label { Text = "GAME MODE", AutoSize = true, Font = new Font(Font.FontFamily, 22, FontStyle.Bold), ForeColor = Color.FromArgb(125, 211, 252) });
        _state.AutoSize = true; _state.Font = new Font(Font.FontFamily, 12, FontStyle.Bold); _state.Margin = new Padding(0, 4, 0, 8); root.Controls.Add(_state);
        _sensors.AutoSize = true; _sensors.ForeColor = Color.Silver; _sensors.Margin = new Padding(0, 0, 0, 14); root.Controls.Add(_sensors);

        var presetPanel = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 12) };
        presetPanel.Controls.Add(new Label { Text = "Session preset", AutoSize = true, Margin = new Padding(0, 7, 12, 0) });
        _preset.DropDownStyle = ComboBoxStyle.DropDownList; _preset.Width = 180; _preset.Items.AddRange(["Normal", "VR", "Racing"]);
        presetPanel.Controls.Add(_preset); root.Controls.Add(presetPanel);

        root.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(590, 0), ForeColor = Color.Gainsboro, Margin = new Padding(0, 0, 0, 12), Text = "Selected apps and services are paused while High Performance and Windows Game Mode are active. OFF always selects Balanced. Administrator permission is requested only when applying or restoring changes." });
        _rules.Dock = DockStyle.Fill; _rules.BackColor = Color.FromArgb(27, 30, 37); _rules.ForeColor = Color.WhiteSmoke; _rules.CheckOnClick = true; _rules.IntegralHeight = false;
        foreach (var rule in SystemActions.Rules) _rules.Items.Add(rule, rule.Enabled && rule.Available);
        _rules.DisplayMember = nameof(AppRule.DisplayName); _rules.ItemCheck += (_, e) =>
        {
            if (e.NewValue == CheckState.Checked && !((AppRule)_rules.Items[e.Index]).Available) e.NewValue = CheckState.Unchecked;
            if (!_loadingPreset && IsHandleCreated) BeginInvoke(SavePreset);
        }; root.Controls.Add(_rules);
        root.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(590, 0), ForeColor = Color.FromArgb(253, 186, 116), Margin = new Padding(0, 12, 0, 12), Text = "Docker/WSL terminates active containers and terminals. Save work first. Use Emergency restore from the tray if a normal restore is interrupted." });
        _toggle.Height = 54; _toggle.Dock = DockStyle.Fill; _toggle.FlatStyle = FlatStyle.Flat; _toggle.Font = new Font(Font.FontFamily, 12, FontStyle.Bold); _toggle.Click += async (_, _) => await ToggleAsync(); root.Controls.Add(_toggle);
        Controls.Add(root);

        _currentPreset = _settings.LastPreset is "VR" or "Racing" ? _settings.LastPreset : "Normal";
        _preset.SelectedItem = _currentPreset; LoadPreset(_currentPreset);
        _preset.SelectedIndexChanged += (_, _) => SwitchPreset();
        UpdateUi();
    }

    private ContextMenuStrip BuildTrayMenu()
    {
        var menu = new ContextMenuStrip(); menu.Items.Add(_trayStatus); menu.Items.Add(_trayVersion); menu.Items.Add(_trayPreset); menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Open", null, (_, _) => ShowWindow());
        _trayToggle.Click += async (_, _) => await ToggleAsync(); menu.Items.Add(_trayToggle);
        menu.Items.Add("Mark slowdown now", null, async (_, _) => await MarkSlowdownAsync());
        menu.Items.Add("Emergency restore", null, async (_, _) => await EmergencyRestoreAsync());
        menu.Items.Add("Open latest summary", null, (_, _) => OpenLatestSummary());
        menu.Items.Add("Open logs", null, (_, _) => OpenLogs());
        menu.Items.Add(new ToolStripSeparator()); menu.Items.Add("Exit", null, (_, _) => Close()); return menu;
    }

    private async void OnLoaded(object? sender, EventArgs e)
    {
        if (_session.Active && MessageBox.Show("An unfinished session was found. Restore everything now?", "Game Mode recovery", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
            await EmergencyRestoreAsync();
        _powerPlan = await SystemActions.GetActivePowerPlanAsync(); UpdateUi();
    }

    private async Task ToggleAsync()
    {
        if (_busy) return; _busy = true; _toggle.Enabled = false;
        try
        {
            ElevatedResult result;
            if (_session.Active) result = await RunElevatedAsync(false, [], _session.PresetName ?? _preset.Text);
            else
            {
                SavePreset(); var selected = _rules.CheckedItems.Cast<AppRule>().ToArray();
                if (selected.Any(x => x.RequiresWslShutdown) && MessageBox.Show("Docker/WSL is selected. Active containers and WSL terminals will terminate. Continue?", "Confirm WSL shutdown", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
                var serviceCount = selected.SelectMany(x => x.ServiceNames).Distinct(StringComparer.OrdinalIgnoreCase).Count();
                if (MessageBox.Show($"Preset: {_preset.Text}\nRules selected: {selected.Length}\nServices potentially stopped: {serviceCount}\nPower plan: High Performance\n\nApply these changes?", "Game Mode preflight", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                result = await RunElevatedAsync(true, selected.Select(x => x.Name).ToArray(), _preset.Text);
            }
            _session = StateStore.Load(); ShowResult(result); _powerPlan = await SystemActions.GetActivePowerPlanAsync();
        }
        finally { _busy = false; _toggle.Enabled = true; UpdateUi(); }
    }

    private async Task<ElevatedResult> RunElevatedAsync(bool enable, string[] names, string preset)
    {
        var folder = Path.Combine(StateStore.Folder, "operations"); Directory.CreateDirectory(folder); var id = Guid.NewGuid().ToString("N");
        var requestPath = Path.Combine(folder, id + ".request.json"); var resultPath = Path.Combine(folder, id + ".result.json");
        await File.WriteAllTextAsync(requestPath, JsonSerializer.Serialize(new ElevatedRequest { Operation = enable ? "enable" : "restore", SelectedRuleNames = names, PresetName = preset, ResultPath = resultPath }));
        try
        {
            using var helper = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, $"--elevated-request \"{requestPath}\"") { UseShellExecute = true, Verb = "runas" });
            if (helper is null) throw new InvalidOperationException("Could not start elevated helper."); await helper.WaitForExitAsync();
            return File.Exists(resultPath) ? JsonSerializer.Deserialize<ElevatedResult>(await File.ReadAllTextAsync(resultPath)) ?? Failure("Invalid helper response.") : Failure("Administrator operation returned no result.");
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) { return Failure("Administrator permission was cancelled."); }
        finally { try { File.Delete(requestPath); File.Delete(resultPath); } catch { } }
    }

    private static ElevatedResult Failure(string message) => new() { Success = false, Messages = [message] };
    private static void WriteActionLog(ElevatedResult result)
    {
        Directory.CreateDirectory(ThermalHistory.LogFolder);
        File.AppendAllLines(Path.Combine(ThermalHistory.LogFolder, "actions.log"), [$"[{DateTimeOffset.Now:O}] Success={result.Success}", .. result.Messages.Select(x => "  " + x)]);
    }
    private static void ShowResult(ElevatedResult result)
    {
        WriteActionLog(result); var warnings = result.Messages.Where(x => !x.StartsWith("OK:", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (!result.Success || warnings.Length > 0) MessageBox.Show(string.Join(Environment.NewLine, warnings), "Game Mode completed with warnings", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    private async Task PollAsync()
    {
        if (_busy) return;
        try
        {
            var canReadCommander = _session.Active && _session.SelectedRuleNames.Any(x => x.StartsWith("Corsair iCUE", StringComparison.OrdinalIgnoreCase));
            var r = _hardware.Read(canReadCommander); var limits = NvidiaMonitor.Describe(r.NvidiaReasons);
            var cooling = r.CoolantTemp.HasValue || r.PumpRpm.HasValue ? $"Coolant {Fmt(r.CoolantTemp)}°C  •  Pump {Fmt(r.PumpRpm)} RPM" : "Coolant/pump unavailable (enable the iCUE shutdown rule)";
            _sensors.Text = $"CPU load {Fmt(r.CpuLoad)}% (temperature unavailable)  •  GPU {Fmt(r.GpuTemp)}°C / {Fmt(r.GpuClock)} MHz\nGPU load {Fmt(r.GpuLoad)}%  •  RAM {Fmt(r.RamUsedMb)} MB  •  VRAM {Fmt(r.VramUsedMb)} MB\n{cooling}  •  NVIDIA limit: {limits}";
            if (_session.Active) { _history.Observe(r); if (++_csvTick >= 3) { _history.Write(r); _csvTick = 0; } }
            var thermal = r.NvidiaReasons.HasFlag(NvidiaClockReasons.SoftwareThermal) || r.NvidiaReasons.HasFlag(NvidiaClockReasons.HardwareThermal);
            if (thermal && !_gpuAlerted) { _gpuAlerted = true; _tray.ShowBalloonTip(5000, "GPU thermal limiting", "NVIDIA reported an active thermal clock limit.", ToolTipIcon.Warning); } else if (!thermal) _gpuAlerted = false;
            HandleCoolingAlerts(r);
            UpdateTrayTooltip(r);
            if (DateTime.Now.Second % 10 < 2) { _powerPlan = await SystemActions.GetActivePowerPlanAsync(); UpdateUi(); }
        }
        catch (Exception ex) { _sensors.Text = "Monitoring unavailable: " + ex.Message; }
    }

    private void HandleCoolingAlerts(ThermalSnapshot r)
    {
        var hot = r.CoolantTemp >= 45;
        if (hot && !_coolantAlerted) { _coolantAlerted = true; _tray.ShowBalloonTip(6000, "Coolant warning", $"Coolant reached {r.CoolantTemp:0.0}°C.", ToolTipIcon.Warning); }
        else if (!hot) _coolantAlerted = false;
        _lowPumpSamples = r.PumpRpm.HasValue && r.PumpRpm < 200 ? _lowPumpSamples + 1 : 0;
        if (_lowPumpSamples >= 8 && !_pumpAlerted) { _pumpAlerted = true; _tray.ShowBalloonTip(8000, "Pump warning", "Pump remained below 200 RPM. Stop the workload and inspect the cooler.", ToolTipIcon.Error); }
        else if (_lowPumpSamples == 0) _pumpAlerted = false;
    }

    private void UpdateUi()
    {
        var active = _session.Active; var duration = active && _session.StartedAt.HasValue ? $" • {DateTimeOffset.Now - _session.StartedAt.Value:hh\\:mm\\:ss}" : "";
        _state.Text = $"{(active ? "ON — optimizations active" : "OFF — system normal")}{duration}\nPower plan: {_powerPlan}"; _state.ForeColor = active ? Color.FromArgb(74, 222, 128) : Color.Silver;
        _toggle.Text = active ? "TURN GAME MODE OFF" : "TURN GAME MODE ON"; _toggle.BackColor = active ? Color.FromArgb(127, 29, 29) : Color.FromArgb(3, 105, 161); _toggle.ForeColor = Color.White;
        _rules.Enabled = _preset.Enabled = !active; _trayStatus.Text = active ? "Game Mode: ON" : "Game Mode: OFF"; _trayVersion.Text = $"Version {Application.ProductVersion.Split('+')[0]}"; _trayPreset.Text = $"Preset: {(active ? _session.PresetName : _preset.Text)}"; _trayToggle.Text = active ? "Turn Game Mode OFF" : "Turn Game Mode ON";
        if (active) _history.Start(_session.PresetName); else _history.Stop();
    }

    private void UpdateTrayTooltip(ThermalSnapshot r)
    {
        var duration = _session.Active && _session.StartedAt.HasValue ? $" | {DateTimeOffset.Now - _session.StartedAt.Value:hh\\:mm\\:ss}" : "";
        _tray.Text = $"Game Mode: {(_session.Active ? "On" : "Off")}{duration} | GPU {Fmt(r.GpuTemp)}°C";
    }

    private void SwitchPreset() { SavePreset(); _currentPreset = _preset.Text; _settings.LastPreset = _currentPreset; LoadPreset(_currentPreset); SettingsStore.Save(_settings); }
    private void LoadPreset(string name)
    {
        _loadingPreset = true; var saved = _settings.Presets.GetValueOrDefault(name);
        for (var i = 0; i < _rules.Items.Count; i++) { var rule = (AppRule)_rules.Items[i]; var check = rule.Available && (saved?.Contains(rule.Name, StringComparer.OrdinalIgnoreCase) ?? (rule.Enabled && !(name == "VR" && rule.Name.StartsWith("Meta/Oculus")) && !(name == "Racing" && rule.Name.StartsWith("Logitech")))); _rules.SetItemChecked(i, check); }
        _loadingPreset = false;
    }
    private void SavePreset() { if (_loadingPreset || string.IsNullOrWhiteSpace(_currentPreset)) return; _settings.Presets[_currentPreset] = _rules.CheckedItems.Cast<AppRule>().Select(x => x.Name).ToList(); SettingsStore.Save(_settings); }

    private async Task EmergencyRestoreAsync() { if (_busy) return; _busy = true; try { var result = await RunElevatedAsync(false, [], _session.PresetName ?? _preset.Text); _session = StateStore.Load(); ShowResult(result); _powerPlan = await SystemActions.GetActivePowerPlanAsync(); UpdateUi(); } finally { _busy = false; } }
    private async Task MarkSlowdownAsync() { try { var path = await Task.Run(ThermalHistory.MarkSlowdown); _tray.ShowBalloonTip(3500, "Slowdown captured", Path.GetFileName(path), ToolTipIcon.Info); } catch (Exception ex) { _tray.ShowBalloonTip(3500, "Capture failed", ex.Message, ToolTipIcon.Error); } }
    private static void OpenLogs() { Directory.CreateDirectory(ThermalHistory.LogFolder); Process.Start(new ProcessStartInfo("explorer.exe", ThermalHistory.LogFolder) { UseShellExecute = true }); }
    private static void OpenLatestSummary() { var latest = Directory.Exists(ThermalHistory.LogFolder) ? Directory.GetFiles(ThermalHistory.LogFolder, "*.summary.txt").OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault() : null; if (latest is null) MessageBox.Show("No completed session summary exists yet.", "Game Mode"); else Process.Start(new ProcessStartInfo(latest) { UseShellExecute = true }); }
    private void ShowWindow() { Show(); WindowState = FormWindowState.Normal; Activate(); }

    private async void OnClosing(object? sender, FormClosingEventArgs e)
    {
        if (_session.Active && !_busy)
        {
            var answer = MessageBox.Show("Turn Game Mode off and restore everything before exiting?", "Game Mode", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (answer == DialogResult.Cancel) { e.Cancel = true; return; }
            if (answer == DialogResult.Yes) { e.Cancel = true; await EmergencyRestoreAsync(); Close(); return; }
        }
        SavePreset(); _timer.Stop(); _history.Dispose(); _hardware.Dispose(); _tray.Visible = false; _tray.Dispose();
    }
    private static string Fmt(float? value) => value?.ToString("0") ?? "—";
}
