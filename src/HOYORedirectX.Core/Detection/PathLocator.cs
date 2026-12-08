using Microsoft.Win32;
using HOYORedirectX.Core.Logging;

namespace HOYORedirectX.Core.Detection;

/// <summary>
/// Read-only discovery of official launcher, installed games, and registered URI targets.
/// </summary>
public static class PathLocator
{
    public const string HkcuHyp = @"Software\miHoYo\HYP\1_1";

    private static readonly string[] LauncherMarks = ["HYP.exe", "launcher.exe", "HoYoPlay.exe"];
    private static readonly string[] GameFolders =
    [
        "Genshin Impact Game", "Genshin Impact",
        "Star Rail Game", "Star Rail", "Honkai Star Rail",
        "ZenlessZoneZero Game", "Zenless Zone Zero"
    ];

    public static string[] FixedDrives()
    {
        var list = new List<string>();
        try
        {
            foreach (DriveInfo d in DriveInfo.GetDrives())
            {
                try
                {
                    if (d.IsReady && d.DriveType == DriveType.Fixed)
                        list.Add(d.RootDirectory.FullName);
                }
                catch { }
            }
        }
        catch { }
        return list.ToArray();
    }

    public static bool IsLauncherDir(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) return false;
        foreach (string mark in LauncherMarks)
        {
            try
            {
                if (File.Exists(Path.Combine(path, mark))) return true;
            }
            catch { }
        }
        return false;
    }

    public static string? DetectLauncher()
    {
        try
        {
            using RegistryKey? k = Registry.CurrentUser.OpenSubKey(HkcuHyp);
            string? p = k?.GetValue("InstallPath") as string;
            if (IsLauncherDir(p)) return p;
        }
        catch (Exception ex)
        {
            AppLog.Warn($"读取启动器注册表失败: {AppLog.Describe(ex)}");
        }

        foreach (string drive in FixedDrives())
        {
            string p = Path.Combine(drive, "miHoYo Launcher");
            if (IsLauncherDir(p)) return p;
        }
        return null;
    }

    public static string? DetectGame(string? bizId, string? exeName)
    {
        if (string.IsNullOrWhiteSpace(exeName)) return null;

        if (!string.IsNullOrWhiteSpace(bizId))
        {
            try
            {
                using RegistryKey? k = Registry.CurrentUser.OpenSubKey(HkcuHyp + "\\" + bizId);
                string? dir = k?.GetValue("GameInstallPath") as string;
                if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                {
                    string exe = Path.Combine(dir, exeName);
                    if (File.Exists(exe)) return exe;
                }
            }
            catch (Exception ex)
            {
                AppLog.Warn($"读取 {bizId} 注册表失败: {AppLog.Describe(ex)}");
            }
        }

        foreach (string drive in FixedDrives())
        {
            foreach (string folder in GameFolders)
            {
                try
                {
                    string exe = Path.Combine(drive, folder, exeName);
                    if (File.Exists(exe)) return exe;
                }
                catch { }
            }
        }
        return null;
    }

    public static bool UriTargetInstalled(string? uri, out string? exe)
    {
        exe = null;
        if (string.IsNullOrWhiteSpace(uri)) return false;
        int sep = uri.IndexOf("://", StringComparison.Ordinal);
        if (sep <= 0) return false;
        string scheme = uri[..sep];

        try
        {
            using RegistryKey? k = Registry.ClassesRoot.OpenSubKey(scheme + @"\shell\open\command");
            string? cmd = k?.GetValue(null) as string;
            exe = Redirect.IfeoRedirect.ExtractExecutableToken(cmd);
            return !string.IsNullOrEmpty(exe) && File.Exists(exe);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Resolves the process name (without .exe) for either an executable path or a registered URI scheme.
    /// </summary>
    public static string? ResolveTargetProcessName(string? targetPath)
    {
        if (string.IsNullOrWhiteSpace(targetPath)) return null;

        string? exePath = null;
        if (Games.LaunchTarget.IsUri(targetPath))
        {
            if (!UriTargetInstalled(targetPath, out exePath))
                return null;
        }
        else if (Games.LaunchTarget.IsExecutable(targetPath))
        {
            exePath = targetPath.Trim().Trim('"');
        }

        if (string.IsNullOrWhiteSpace(exePath)) return null;
        try
        {
            string name = Path.GetFileNameWithoutExtension(exePath);
            return string.IsNullOrWhiteSpace(name) ? null : name;
        }
        catch
        {
            return null;
        }
    }

    private static readonly string[] BuiltInThirdPartyLaunchers =
    [
        "Snap.Hutao",
        "Snap.Hutao.Remastered",
        "Starward",
        "CollapseLauncher",
        "unlockfps_nc",
        "genshin-fps-unlock"
    ];

    private static readonly HashSet<string> ExcludedProactiveProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "hyp", "hyphelper", "launcher", "hoyoplay",
        "HOYORedirectX", "stubw",
        "cmd", "powershell", "pwsh", "conhost", "explorer", "wt"
    };

    /// <summary>
    /// Collects third-party launcher/injector process names (without .exe) that should trigger
    /// proactive IFEO yield when opened visibly by the user: built-in well-known launchers plus
    /// any enabled BeforeGame targets configured across games, excluding official launchers,
    /// system shells, and the game executables themselves.
    /// </summary>
    public static List<string> CollectWatchedLauncherProcesses(Config.AppConfigData? config)
    {
        var excluded = new HashSet<string>(ExcludedProactiveProcesses, StringComparer.OrdinalIgnoreCase);
        foreach (Games.GameProfile g in Games.GameCatalog.GetAllWithCustom(config?.CustomGames))
        {
            string exeName = Path.GetFileNameWithoutExtension(g.ExeName);
            if (!string.IsNullOrWhiteSpace(exeName))
                excluded.Add(exeName);
        }

        if (config is not null)
        {
            foreach (Config.GameConfigData gc in config.Games.Values)
            {
                if (!string.IsNullOrWhiteSpace(gc.ExePath))
                {
                    string exeName = Path.GetFileNameWithoutExtension(gc.ExePath.Trim().Trim('"'));
                    if (!string.IsNullOrWhiteSpace(exeName))
                        excluded.Add(exeName);
                }
            }
        }

        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAdd(string? procName)
        {
            if (string.IsNullOrWhiteSpace(procName)) return;
            string clean = procName.Trim();
            if (clean.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                clean = clean[..^4];
            if (string.IsNullOrWhiteSpace(clean) || excluded.Contains(clean)) return;
            if (seen.Add(clean))
                result.Add(clean);
        }

        foreach (string builtIn in BuiltInThirdPartyLaunchers)
            TryAdd(builtIn);

        if (config is not null)
        {
            foreach (Config.GameConfigData gc in config.Games.Values)
            {
                Games.LaunchProfilePreset? active = gc.Profiles.FirstOrDefault(p =>
                    string.Equals(p.Id, gc.ActiveProfileId, StringComparison.OrdinalIgnoreCase))
                    ?? gc.Profiles.FirstOrDefault();
                if (active is null) continue;

                foreach (Games.TargetEntry t in active.Targets)
                {
                    if (t is null || !t.Enabled || string.IsNullOrWhiteSpace(t.Path)) continue;
                    if (t.EffectiveTiming != Games.TargetTiming.BeforeGame) continue;
                    TryAdd(ResolveTargetProcessName(t.Path));
                }
            }
        }

        return result;
    }
}
