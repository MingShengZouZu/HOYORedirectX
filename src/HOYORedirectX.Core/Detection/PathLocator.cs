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
}
