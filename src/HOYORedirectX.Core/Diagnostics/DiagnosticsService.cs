using System.Diagnostics;
using System.Text;
using HOYORedirectX.Core.Config;
using HOYORedirectX.Core.Games;
using HOYORedirectX.Core.Logging;
using HOYORedirectX.Core.Redirect;

namespace HOYORedirectX.Core.Diagnostics;

/// <summary>
/// Exports a single redacted, read-only diagnostic text report to the user's Desktop.
/// </summary>
public static class DiagnosticsService
{
    public static string Export(ConfigService config)
    {
        string baseDir = config.BaseDir;
        string stubPath = Path.Combine(baseDir, AppInfo.StubExe);

        var sb = new StringBuilder();
        sb.AppendLine($"{AppInfo.ProductName} Diagnostics");
        sb.AppendLine($"version : {AppInfo.Version}");
        sb.AppendLine($"time    : {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"os      : {Environment.OSVersion.VersionString}");
        sb.AppendLine($"base    : {baseDir}");
        sb.AppendLine($"stub    : {stubPath}  exists={File.Exists(stubPath)}");
        sb.AppendLine();

        sb.AppendLine($"[config] {config.ConfigPath}");
        try
        {
            if (File.Exists(config.ConfigPath))
                sb.AppendLine(File.ReadAllText(config.ConfigPath, Encoding.UTF8));
            else
                sb.AppendLine("  <missing>");
        }
        catch (Exception ex)
        {
            sb.AppendLine($"  <read failed: {ex.Message}>");
        }
        sb.AppendLine();

        sb.AppendLine("[games]");
        foreach (GameProfile g in GameCatalog.All)
        {
            GameConfigData gc = config.Data.GetOrCreateGame(g.Id);
            IfeoStatus status = IfeoRedirect.GetStatus(gc.ExePath, stubPath);
            sb.AppendLine($"  {g.Id} ({g.DisplayName})");
            sb.AppendLine($"    exe    : {(string.IsNullOrEmpty(gc.ExePath) ? "(none)" : gc.ExePath)} [{(File.Exists(gc.ExePath) ? "ok" : "missing")}]");
            sb.AppendLine($"    mode   : {gc.LaunchMode} -> effective {config.Data.EffectiveLaunchMode(g.Id)}");
            sb.AppendLine($"    ifeo   : {status.State} ({status.RawValue ?? "(empty)"})");
            for (int i = 0; i < gc.Targets.Count; i++)
            {
                TargetEntry t = gc.Targets[i];
                sb.AppendLine($"    target {i}: [{(t.AfterGame ? "after" : "before")},{(t.Enabled ? "on" : "off")}] {t.Path}" +
                    (string.IsNullOrWhiteSpace(t.Args) ? "" : $" args={AppLog.Redact(t.Args)}"));
            }
        }
        sb.AppendLine();

        sb.AppendLine("[processes]");
        string[] names = ["HOYORedirectX", "stubw", "HYP", "HoYoPlay", "YuanShen", "StarRail", "ZenlessZoneZero"];
        foreach (string n in names)
        {
            Process[] ps;
            try { ps = Process.GetProcessesByName(n); } catch { continue; }
            foreach (Process pr in ps)
            {
                try
                {
                    string path = "?";
                    try { path = pr.MainModule?.FileName ?? "?"; } catch { }
                    sb.AppendLine($"  {n} pid={pr.Id} {path}");
                }
                finally
                {
                    pr.Dispose();
                }
            }
        }
        sb.AppendLine();

        sb.AppendLine($"[launch log tail] {AppLog.FilePath}");
        AppendRedactedTail(sb, AppLog.FilePath, 120);

        string dir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) dir = Path.GetTempPath();
        string file = Path.Combine(dir, $"HOYORedirectX-diag-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
        File.WriteAllText(file, sb.ToString(), Encoding.UTF8);
        return file;
    }

    private static void AppendRedactedTail(StringBuilder sb, string path, int lines)
    {
        try
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                sb.AppendLine("  <no log>");
                return;
            }
            string[] all = File.ReadAllLines(path, Encoding.UTF8);
            int from = Math.Max(0, all.Length - lines);
            for (int i = from; i < all.Length; i++)
                sb.AppendLine("  " + AppLog.Redact(all[i]));
        }
        catch (Exception ex)
        {
            sb.AppendLine($"  <read failed: {ex.Message}>");
        }
    }
}
