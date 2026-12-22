using System.Text.Json.Serialization;
using HOYORedirectX.Core.Games;
using HOYORedirectX.Core.Redirect;
using HOYORedirectX.Core.Runtime;
using HOYORedirectX.Core.Update;

namespace HOYORedirectX.Core.Config;

public sealed class GameConfigData
{
    public string ExePath { get; set; } = "";
    public string ActiveProfileId { get; set; } = "default";
    public List<LaunchProfilePreset> Profiles { get; set; } = [];

    // Legacy v2 deserialization-only migration fields (never written once Profiles is populated)
    [JsonPropertyName("LaunchMode")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LaunchMode? LegacyLaunchMode { get; set; }

    [JsonPropertyName("TargetsCustomized")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? LegacyTargetsCustomized { get; set; }

    [JsonPropertyName("Targets")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<TargetEntry>? LegacyTargets { get; set; }

    [JsonIgnore]
    public LaunchMode LaunchMode
    {
        get => EnsureActiveProfile().LaunchMode;
        set => EnsureActiveProfile().LaunchMode = value;
    }

    [JsonIgnore]
    public bool TargetsCustomized
    {
        get => EnsureActiveProfile().TargetsCustomized;
        set => EnsureActiveProfile().TargetsCustomized = value;
    }

    [JsonIgnore]
    public List<TargetEntry> Targets
    {
        get => EnsureActiveProfile().Targets;
        set => EnsureActiveProfile().Targets = value ?? [];
    }

    public LaunchProfilePreset EnsureActiveProfile(string defaultTarget = "")
    {
        if (Profiles.Count == 0)
        {
            var initial = new LaunchProfilePreset
            {
                Id = "default",
                Name = "默认预设",
                LaunchMode = LegacyLaunchMode ?? LaunchMode.Auto,
                TargetsCustomized = LegacyTargetsCustomized ?? false,
                Targets = LegacyTargets is { Count: > 0 } ? LegacyTargets : []
            };
            if (!initial.TargetsCustomized && initial.Targets.Count == 0 && !string.IsNullOrEmpty(defaultTarget))
            {
                initial.Targets.Add(new TargetEntry
                {
                    Path = defaultTarget,
                    Enabled = true,
                    Timing = TargetTiming.BeforeGame,
                    WindowStyle = LaunchTarget.RecommendWindowStyle(defaultTarget).Style
                });
            }
            Profiles.Add(initial);
            ActiveProfileId = initial.Id;
        }

        // Clear legacy fields so config.json only writes the single-source-of-truth Profiles array
        LegacyLaunchMode = null;
        LegacyTargetsCustomized = null;
        LegacyTargets = null;

        LaunchProfilePreset active = Profiles.FirstOrDefault(p =>
            string.Equals(p.Id, ActiveProfileId, StringComparison.OrdinalIgnoreCase)) ?? Profiles[0];
        ActiveProfileId = active.Id;
        return active;
    }
}

public sealed class AppConfigData
{
    public int SchemaVersion { get; set; } = 3;
    public string LauncherDir { get; set; } = "";
    public string SelectedGameId { get; set; } = GameCatalog.GenshinId;
    public bool RedirectIntentOn { get; set; }
    public string ThemeMode { get; set; } = "system"; // system | dark | light
    public string Language { get; set; } = "zh-CN";   // zh-CN | en-US
    public bool MinimizeToTray { get; set; }
    public bool AutoStartOnBoot { get; set; }
    public string CloseButtonAction { get; set; } = "ask"; // ask | tray | exit
    public string UpdateChannel { get; set; } = "auto";    // auto | mirror | direct
    public string CustomUpdateMirror { get; set; } = "";
    public bool OnboardingCompleted { get; set; }
    public int AfterTimeoutSec { get; set; } = 300;
    public long LastUpdateCheckUtcTicks { get; set; }
    public List<CustomGameDefinition> CustomGames { get; set; } = [];
    public List<string> SuspendedGameIds { get; set; } = [];
    public List<CustomToolRule> CustomToolRules { get; set; } = [];
    public Dictionary<string, GameConfigData> Games { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public GameConfigData GetOrCreateGame(string gameId)
    {
        GameProfile profile = GameCatalog.Find(gameId, CustomGames);
        if (!Games.TryGetValue(profile.Id, out GameConfigData? data) || data is null)
        {
            data = new GameConfigData();
            Games[profile.Id] = data;
        }
        data.EnsureActiveProfile(profile.DefaultTarget);
        return data;
    }

    public LaunchMode EffectiveLaunchMode(string gameId)
    {
        GameConfigData g = GetOrCreateGame(gameId);
        LaunchProfilePreset active = g.EnsureActiveProfile();
        if (active.LaunchMode != LaunchMode.Auto) return active.LaunchMode;
        bool hasEnabledBefore = active.Targets.Any(t =>
            t.Enabled && t.EffectiveTiming == TargetTiming.BeforeGame && !string.IsNullOrWhiteSpace(t.Path));
        return hasEnabledBefore ? LaunchMode.ByTarget : LaunchMode.BySelf;
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(AppConfigData))]
[JsonSerializable(typeof(PendingNote))]
[JsonSerializable(typeof(YieldState))]
[JsonSerializable(typeof(GitHubReleaseDto))]
[JsonSerializable(typeof(List<LaunchHistoryRecord>))]
public partial class AppJsonContext : JsonSerializerContext
{
}
