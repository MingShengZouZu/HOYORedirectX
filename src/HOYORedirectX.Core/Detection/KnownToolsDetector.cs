using HOYORedirectX.Core.Games;
using Microsoft.Win32;

namespace HOYORedirectX.Core.Detection;

public sealed record DiscoveredTool(
    string GameId,
    string Name,
    string Path,
    TargetTiming SuggestedTiming,
    int SuggestedDelaySec,
    string Description,
    TargetWindowStyle SuggestedWindowStyle = TargetWindowStyle.Normal);

/// <summary>
/// Auto-discovers popular community tools for 1-click target pipeline insertion,
/// strictly scoped to the selected game so tools for one game are never added to another.
/// Supports built-in rules, user-defined CustomToolRules from config.json, common user folders, and Uninstall registry entries.
/// </summary>
public static class KnownToolsDetector
{
    public static List<DiscoveredTool> Discover(string? gameId = null, IEnumerable<CustomToolRule>? customRules = null)
    {
        var results = new List<DiscoveredTool>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        bool MatchesGame(string targetGameId) =>
            string.IsNullOrWhiteSpace(gameId) ||
            string.Equals(gameId, targetGameId, StringComparison.OrdinalIgnoreCase);

        void TryAdd(DiscoveredTool item)
        {
            if (seenPaths.Add(item.Path))
                results.Add(item);
        }

        // 1. Snap Hutao (URI protocol — Genshin CN only)
        if (MatchesGame(GameCatalog.GenshinId) && PathLocator.UriTargetInstalled("hutao://launch/", out _))
        {
            TryAdd(new(
                GameCatalog.GenshinId,
                "Snap Hutao (协议直启)",
                "hutao://launch/",
                TargetTiming.BeforeGame,
                0,
                "通过 hutao://launch/ 隐身启动原神，游戏起来后自动收进托盘",
                TargetWindowStyle.Stealth));
        }

        // 2. Built-in + user custom tool rules (each strictly bound to its target game)
        var rules = new List<(string GameId, string Name, string[] Folders, string Pattern, TargetTiming Timing, int Delay, string Desc)>
        {
            (GameCatalog.GenshinId, "BetterGI (更好的原神)", ["BetterGI", "Tools\\BetterGI", "Games\\BetterGI"], "BetterGI.exe", TargetTiming.AfterGame, 5, "游戏启动后自动拉起 BetterGI"),
            (GameCatalog.StarRailId, "三月七小助手", ["March7thAssistant", "March7th", "Tools\\March7thAssistant"], "March7th Assistant.exe", TargetTiming.BeforeGame, 0, "崩坏：星穹铁道自动化助手"),
            (GameCatalog.ZenlessId, "绝区零一条龙", ["ZenlessZoneZero-OneDragon", "OneDragon", "Tools\\OneDragon"], "OneDragon*.exe", TargetTiming.BeforeGame, 0, "绝区零自动化一条龙工具")
        };

        if (customRules is not null)
        {
            foreach (CustomToolRule cr in customRules)
            {
                if (string.IsNullOrWhiteSpace(cr.GameId) || string.IsNullOrWhiteSpace(cr.Pattern)) continue;
                rules.Add((
                    cr.GameId,
                    string.IsNullOrWhiteSpace(cr.Name) ? cr.Pattern : cr.Name,
                    cr.Folders is { Count: > 0 } ? [.. cr.Folders] : [""],
                    cr.Pattern,
                    cr.Timing,
                    Math.Clamp(cr.DelaySeconds, 0, 120),
                    cr.Description ?? ""));
            }
        }

        List<string> searchRoots = BuildSearchRoots();
        List<string> uninstallDirs = CollectUninstallLocations();

        foreach (var rule in rules)
        {
            if (!MatchesGame(rule.GameId)) continue;

            string? hit = FindMatchingExecutable(searchRoots, rule.Folders, rule.Pattern)
                       ?? FindInDirectories(uninstallDirs, rule.Pattern);

            if (hit is not null)
                TryAdd(new(rule.GameId, rule.Name, hit, rule.Timing, rule.Delay, rule.Desc));
        }

        return results;
    }

    private static List<string> BuildSearchRoots()
    {
        var roots = new List<string>(PathLocator.FixedDrives());
        string[] extra =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)
        ];
        foreach (string dir in extra)
        {
            if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                roots.Add(dir);
        }
        return roots;
    }

    private static string? FindMatchingExecutable(List<string> roots, string[] folders, string pattern)
    {
        foreach (string root in roots)
        {
            foreach (string folder in folders)
            {
                try
                {
                    string dir = string.IsNullOrWhiteSpace(folder) ? root : Path.Combine(root, folder);
                    if (!Directory.Exists(dir)) continue;
                    string[] files = Directory.GetFiles(dir, pattern, SearchOption.TopDirectoryOnly);
                    if (files.Length > 0) return files[0];
                }
                catch { }
            }
        }
        return null;
    }

    private static string? FindInDirectories(List<string> dirs, string pattern)
    {
        foreach (string dir in dirs)
        {
            try
            {
                if (!Directory.Exists(dir)) continue;
                string[] files = Directory.GetFiles(dir, pattern, SearchOption.TopDirectoryOnly);
                if (files.Length > 0) return files[0];
            }
            catch { }
        }
        return null;
    }

    private static List<string> CollectUninstallLocations()
    {
        var dirs = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Scan(RegistryKey hive, string subPath)
        {
            try
            {
                using RegistryKey? k = hive.OpenSubKey(subPath);
                if (k is null) return;
                foreach (string name in k.GetSubKeyNames())
                {
                    try
                    {
                        using RegistryKey? app = k.OpenSubKey(name);
                        if (app is null) continue;
                        string? loc = (app.GetValue("InstallLocation") as string)?.Trim().Trim('"');
                        if (!string.IsNullOrWhiteSpace(loc) && Directory.Exists(loc) && seen.Add(loc))
                            dirs.Add(loc);

                        string? icon = (app.GetValue("DisplayIcon") as string)?.Trim().Trim('"');
                        if (!string.IsNullOrWhiteSpace(icon))
                        {
                            int comma = icon.IndexOf(',');
                            if (comma > 0) icon = icon[..comma].Trim().Trim('"');
                            string? iconDir = Path.GetDirectoryName(icon);
                            if (!string.IsNullOrWhiteSpace(iconDir) && Directory.Exists(iconDir) && seen.Add(iconDir))
                                dirs.Add(iconDir);
                        }
                    }
                    catch { }
                }
            }
            catch { }
        }

        Scan(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Uninstall");
        Scan(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
        Scan(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall");
        return dirs;
    }
}
