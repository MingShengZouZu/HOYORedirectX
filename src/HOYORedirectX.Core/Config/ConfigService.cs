using System.Text;
using System.Text.Json;
using HOYORedirectX.Core.Detection;
using HOYORedirectX.Core.Games;
using HOYORedirectX.Core.Logging;
using HOYORedirectX.Core.Redirect;

namespace HOYORedirectX.Core.Config;

public enum CheckLevel
{
    Ok,
    Warning,
    Error
}

public sealed record SelfCheckItem(string Title, CheckLevel Level, string Detail);

/// <summary>
/// Manages portable config.json persistence with atomic unique-temp replacement,
/// .bak recovery, and automatic one-time migration from legacy v1.x config.ini.
/// </summary>
public sealed class ConfigService
{
    private readonly object _gate = new();
    public string BaseDir { get; }
    public string ConfigPath => Path.Combine(BaseDir, AppInfo.ConfigJsonFile);
    public string LegacyIniPath => Path.Combine(BaseDir, AppInfo.LegacyConfigIniFile);
    public bool IsFirstRun { get; private set; }

    public AppConfigData Data { get; private set; } = new();

    public ConfigService(string? baseDir = null)
    {
        BaseDir = string.IsNullOrWhiteSpace(baseDir)
            ? AppContext.BaseDirectory.TrimEnd('\\')
            : baseDir.TrimEnd('\\');
    }

    public AppConfigData Load()
    {
        lock (_gate)
        {
            if (File.Exists(ConfigPath))
            {
                AppConfigData? loaded = TryReadJson(ConfigPath) ?? TryReadJson(ConfigPath + ".bak");
                if (loaded is not null)
                {
                    Normalize(loaded);
                    Data = loaded;
                    IsFirstRun = false;
                    return Data;
                }
            }

            if (File.Exists(LegacyIniPath))
            {
                AppConfigData migrated = MigrateLegacyIni(File.ReadAllLines(LegacyIniPath, Encoding.UTF8));
                Normalize(migrated);
                Data = migrated;
                IsFirstRun = false;
                Save();
                AppLog.Info("已从旧版 config.ini 自动迁移至 config.json");
                return Data;
            }

            Data = CreateDefault();
            IsFirstRun = true;
            return Data;
        }
    }

    public bool Save()
    {
        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(BaseDir);
                Normalize(Data);
                string json = JsonSerializer.Serialize(Data, AppJsonContext.Default.AppConfigData);
                string tmp = ConfigPath + $".{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
                string bak = ConfigPath + ".bak";

                File.WriteAllText(tmp, json, Encoding.UTF8);
                if (File.Exists(ConfigPath))
                {
                    try
                    {
                        File.Replace(tmp, ConfigPath, bak, ignoreMetadataErrors: true);
                    }
                    catch
                    {
                        File.Copy(tmp, ConfigPath, overwrite: true);
                        try { File.Delete(tmp); } catch { }
                    }
                }
                else
                {
                    File.Move(tmp, ConfigPath, overwrite: true);
                }

                IsFirstRun = false;
                return true;
            }
            catch (Exception ex)
            {
                AppLog.Error("保存 config.json 失败", ex);
                return false;
            }
        }
    }

    public bool ExportTo(string destinationPath)
    {
        lock (_gate)
        {
            try
            {
                Normalize(Data);
                string json = JsonSerializer.Serialize(Data, AppJsonContext.Default.AppConfigData);
                string? dir = Path.GetDirectoryName(destinationPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(destinationPath, json, Encoding.UTF8);
                return true;
            }
            catch (Exception ex)
            {
                AppLog.Error($"导出配置失败: {destinationPath}", ex);
                return false;
            }
        }
    }

    public bool ImportFrom(string sourcePath, out string? error)
    {
        error = null;
        if (!File.Exists(sourcePath))
        {
            error = "找不到指定的配置文件。";
            return false;
        }

        lock (_gate)
        {
            try
            {
                AppConfigData? imported;
                string raw = File.ReadAllText(sourcePath, Encoding.UTF8).TrimStart();
                if (raw.StartsWith('{'))
                {
                    imported = JsonSerializer.Deserialize(raw, AppJsonContext.Default.AppConfigData);
                }
                else
                {
                    imported = MigrateLegacyIni(File.ReadAllLines(sourcePath, Encoding.UTF8));
                }

                if (imported is null)
                {
                    error = "配置文件内容无效。";
                    return false;
                }

                Normalize(imported);
                Data = imported;
                Save();
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                AppLog.Error($"导入配置失败: {sourcePath}", ex);
                return false;
            }
        }
    }

    public void AutoDetectAll(bool overwriteExisting = false)
    {
        lock (_gate)
        {
            if (overwriteExisting || !PathLocator.IsLauncherDir(Data.LauncherDir))
            {
                string? launcher = PathLocator.DetectLauncher();
                if (!string.IsNullOrEmpty(launcher)) Data.LauncherDir = launcher;
            }

            foreach (GameProfile g in GameCatalog.GetAllWithCustom(Data.CustomGames))
            {
                GameConfigData gc = Data.GetOrCreateGame(g.Id);
                if (overwriteExisting || string.IsNullOrWhiteSpace(gc.ExePath) || !File.Exists(gc.ExePath))
                {
                    string? found = PathLocator.DetectGame(g.IsCustom ? null : g.Id, g.ExeName);
                    if (!string.IsNullOrEmpty(found)) gc.ExePath = found;
                }
            }
        }
    }

    public List<SelfCheckItem> RunSelfCheck(string gameId)
    {
        var items = new List<SelfCheckItem>(5);
        GameProfile profile = GameCatalog.Find(gameId, Data.CustomGames);
        GameConfigData gc = Data.GetOrCreateGame(profile.Id);
        LaunchProfilePreset activeProfile = gc.EnsureActiveProfile(profile.DefaultTarget);

        // 1. Launcher
        if (PathLocator.IsLauncherDir(Data.LauncherDir))
            items.Add(new("官方启动器", CheckLevel.Ok, Data.LauncherDir));
        else
            items.Add(new("官方启动器", CheckLevel.Warning, "未检测到米哈游启动器目录（可点击自动检测或手动指定）"));

        // 2. Game executable
        if (!string.IsNullOrWhiteSpace(gc.ExePath) && File.Exists(gc.ExePath))
            items.Add(new($"{profile.DisplayName}主程序", CheckLevel.Ok, gc.ExePath));
        else
            items.Add(new($"{profile.DisplayName}主程序", CheckLevel.Error, $"未配置或找不到 {profile.ExeName}"));

        // 3. Stub executable
        string stubPath = Path.Combine(BaseDir, AppInfo.StubExe);
        if (File.Exists(stubPath))
            items.Add(new("重定向外壳 (stubw.exe)", CheckLevel.Ok, stubPath));
        else
            items.Add(new("重定向外壳 (stubw.exe)", CheckLevel.Error, $"缺少 {stubPath}"));

        // 4. Launch targets
        List<TargetEntry> enabledTargets = activeProfile.Targets.Where(t => t.Enabled && !string.IsNullOrWhiteSpace(t.Path)).ToList();
        if (enabledTargets.Count == 0)
        {
            items.Add(new("启动目标", activeProfile.LaunchMode == LaunchMode.ByTarget ? CheckLevel.Error : CheckLevel.Warning,
                activeProfile.LaunchMode == LaunchMode.ByTarget ? "第三方启动器模式下至少需要一条启用的目标" : "未配置启用的目标，将直接拉起游戏"));
        }
        else
        {
            var invalid = enabledTargets.Where(t => !IsTargetReady(t.Path)).ToList();
            if (invalid.Count == 0)
                items.Add(new("启动目标", CheckLevel.Ok, $"已就绪 {enabledTargets.Count} 项（{string.Join("、", enabledTargets.Select(t => t.Display))}）"));
            else
                items.Add(new("启动目标", CheckLevel.Error, $"以下目标不可用：{string.Join("、", invalid.Select(t => t.Display))}"));
        }

        // 5. IFEO status
        IfeoStatus status = IfeoRedirect.GetStatus(gc.ExePath, stubPath);
        items.Add(status.State switch
        {
            IfeoState.EnabledByUs => new("IFEO 注册表状态", CheckLevel.Ok, "已接管，指向当前外壳"),
            IfeoState.OwnedByOther => new("IFEO 注册表状态", CheckLevel.Warning, $"被其它程序占用：{status.RawValue}"),
            _ => new("IFEO 注册表状态", CheckLevel.Ok, "未接管（原生启动）")
        });

        return items;
    }

    public static bool IsTargetReady(string? target)
    {
        if (string.IsNullOrWhiteSpace(target)) return false;
        if (LaunchTarget.IsUri(target))
            return PathLocator.UriTargetInstalled(target, out _);
        string clean = target.Trim().Trim('"');
        return LaunchTarget.IsSupportedFileTarget(clean) && File.Exists(clean);
    }

    private static AppConfigData CreateDefault()
    {
        var data = new AppConfigData();
        foreach (GameProfile g in GameCatalog.All)
            data.GetOrCreateGame(g.Id);
        return data;
    }

    private static AppConfigData? TryReadJson(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            string json = File.ReadAllText(path, Encoding.UTF8);
            return JsonSerializer.Deserialize(json, AppJsonContext.Default.AppConfigData);
        }
        catch (Exception ex)
        {
            AppLog.Warn($"读取配置失败 ({path}): {AppLog.Describe(ex)}");
            return null;
        }
    }

    private static void Normalize(AppConfigData data)
    {
        data.SchemaVersion = 3;
        data.CustomGames ??= [];
        data.SelectedGameId = GameCatalog.Find(data.SelectedGameId, data.CustomGames).Id;
        data.AfterTimeoutSec = Math.Clamp(data.AfterTimeoutSec, 30, 3600);
        if (data.ThemeMode is not ("system" or "dark" or "light"))
            data.ThemeMode = "system";
        if (data.Language is not ("zh-CN" or "en-US"))
            data.Language = "zh-CN";

        var normalizedGames = new Dictionary<string, GameConfigData>(StringComparer.OrdinalIgnoreCase);
        foreach (GameProfile g in GameCatalog.GetAllWithCustom(data.CustomGames))
        {
            if (data.Games.TryGetValue(g.Id, out GameConfigData? gc) && gc is not null)
            {
                gc.Targets ??= [];
                gc.Profiles ??= [];
                gc.EnsureActiveProfile(g.DefaultTarget);
                normalizedGames[g.Id] = gc;
            }
            else
            {
                var fresh = new GameConfigData();
                fresh.EnsureActiveProfile(g.DefaultTarget);
                normalizedGames[g.Id] = fresh;
            }
        }
        data.Games = normalizedGames;
    }

    /// <summary>
    /// Lossless migration parser for v1.x config.ini files.
    /// </summary>
    public static AppConfigData MigrateLegacyIni(string[] lines)
    {
        var data = new AppConfigData();
        var indexedTargets = new Dictionary<string, SortedDictionary<int, TargetEntry>>(StringComparer.OrdinalIgnoreCase);
        var legacySingleTarget = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (string rawLine in lines)
        {
            string s = rawLine.Trim();
            if (s.Length == 0 || s.StartsWith('#') || s.StartsWith(';')) continue;
            int eq = s.IndexOf('=');
            if (eq <= 0) continue;

            string key = s[..eq].Trim().ToLowerInvariant();
            string val = s[(eq + 1)..].Trim();
            if (val.Length == 0) continue;

            switch (key)
            {
                case "launcherdir": data.LauncherDir = val; continue;
                case "redirecton": data.RedirectIntentOn = val == "1"; continue;
                case "dark": data.ThemeMode = val != "0" ? "dark" : "light"; continue;
                case "theme": data.ThemeMode = val; continue;
                case "lastupdatecheck":
                    if (long.TryParse(val, out long ticks)) data.LastUpdateCheckUtcTicks = ticks;
                    continue;
                case "aftertimeout":
                    if (int.TryParse(val, out int sec)) data.AfterTimeoutSec = Math.Clamp(sec, 30, 3600);
                    continue;
                case "selected": data.SelectedGameId = GameCatalog.Find(val).Id; continue;
                case "gameexe":
                    data.GetOrCreateGame(GameCatalog.GenshinId).ExePath = val;
                    continue;
            }

            foreach (GameProfile g in GameCatalog.All)
            {
                string pre = g.Id.ToLowerInvariant();
                if (key == pre + "_exe")
                {
                    data.GetOrCreateGame(g.Id).ExePath = val;
                    break;
                }
                if (key == pre + "_launch")
                {
                    GameConfigData gc = data.GetOrCreateGame(g.Id);
                    LaunchMode mode = val[0] switch
                    {
                        's' or 'S' => LaunchMode.BySelf,
                        't' or 'T' => LaunchMode.ByTarget,
                        _ => LaunchMode.Auto
                    };
                    gc.LaunchMode = mode;
                    gc.EnsureActiveProfile(g.DefaultTarget).LaunchMode = mode;
                    break;
                }
                if (key == pre + "_target")
                {
                    legacySingleTarget[g.Id] = val;
                    break;
                }

                string tPre = pre + "_target_";
                if (key.StartsWith(tPre, StringComparison.Ordinal))
                {
                    string rest = key[tPre.Length..];
                    int us = rest.IndexOf('_');
                    string idxStr = us >= 0 ? rest[..us] : rest;
                    string prop = us >= 0 ? rest[(us + 1)..] : "path";

                    if (int.TryParse(idxStr, out int idx) && idx >= 0)
                    {
                        if (!indexedTargets.TryGetValue(g.Id, out var map))
                        {
                            map = new SortedDictionary<int, TargetEntry>();
                            indexedTargets[g.Id] = map;
                        }
                        if (!map.TryGetValue(idx, out TargetEntry? entry))
                        {
                            entry = new TargetEntry();
                            map[idx] = entry;
                        }
                        switch (prop)
                        {
                            case "path": entry.Path = val; break;
                            case "args": entry.Args = val; break;
                            case "after": entry.AfterGame = val == "1"; break;
                            case "enabled": entry.Enabled = val != "0"; break;
                        }
                    }
                    break;
                }
            }
        }

        foreach (GameProfile g in GameCatalog.All)
        {
            GameConfigData gc = data.GetOrCreateGame(g.Id);
            LaunchProfilePreset active = gc.EnsureActiveProfile(g.DefaultTarget);
            if (indexedTargets.TryGetValue(g.Id, out var map) && map.Count > 0)
            {
                active.Targets = map.Values.Where(t => !string.IsNullOrWhiteSpace(t.Path)).ToList();
                active.TargetsCustomized = true;
            }
            else if (legacySingleTarget.TryGetValue(g.Id, out string? single))
            {
                active.Targets = [new TargetEntry { Path = single, Enabled = true }];
                active.TargetsCustomized = true;
            }
            gc.EnsureActiveProfile(g.DefaultTarget);
        }

        return data;
    }
}
