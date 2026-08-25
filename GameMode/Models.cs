using System.Text.Json;

namespace GameMode;

internal sealed class AppRule
{
    public required string Name { get; init; }
    public required string[] ProcessNames { get; init; }
    public string[] ServiceNames { get; init; } = [];
    public bool Enabled { get; set; }
    public bool RequiresWslShutdown { get; init; }
    public bool RestartProcess { get; init; } = true;
    public bool Available { get; set; } = true;
    public string DisplayName => Available ? Name : $"{Name} (not detected)";
}

internal sealed class SessionState
{
    public bool Active { get; set; }
    public string? PreviousPowerScheme { get; set; }
    public string? PresetName { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public List<string> SelectedRuleNames { get; set; } = [];
    public bool GameModeValueExisted { get; set; }
    public int? PreviousGameModeValue { get; set; }
    public bool AllowGameModeValueExisted { get; set; }
    public int? PreviousAllowGameModeValue { get; set; }
    public List<StoppedApp> StoppedApps { get; set; } = [];
    public List<string> StoppedServices { get; set; } = [];
}

internal sealed class ElevatedRequest
{
    public required string Operation { get; init; }
    public string[] SelectedRuleNames { get; init; } = [];
    public string PresetName { get; init; } = "Normal";
    public required string ResultPath { get; init; }
}

internal sealed class ElevatedResult
{
    public bool Success { get; init; }
    public List<string> Messages { get; init; } = [];
}

internal sealed class AppSettings
{
    public string LastPreset { get; set; } = "Normal";
    public Dictionary<string, List<string>> Presets { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

internal sealed class StoppedApp
{
    public required string RuleName { get; init; }
    public required string ExecutablePath { get; init; }
}

internal static class StateStore
{
    public static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GameMode");
    private static readonly string FilePath = Path.Combine(Folder, "session.json");

    public static SessionState Load()
    {
        try
        {
            return File.Exists(FilePath)
                ? JsonSerializer.Deserialize<SessionState>(File.ReadAllText(FilePath)) ?? new()
                : new();
        }
        catch { return new(); }
    }

    public static void Save(SessionState state)
    {
        Directory.CreateDirectory(Folder);
        var temporary = FilePath + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(state, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temporary, FilePath, true);
    }
}

internal static class SettingsStore
{
    private static readonly string FilePath = Path.Combine(StateStore.Folder, "settings.json");
    public static AppSettings Load()
    {
        try { return File.Exists(FilePath) ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new() : new(); }
        catch { return new(); }
    }
    public static void Save(AppSettings settings)
    {
        Directory.CreateDirectory(StateStore.Folder);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));
    }
}
