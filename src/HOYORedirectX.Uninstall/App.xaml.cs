using System.Diagnostics;
using System.IO;
using System.Windows;
using HOYORedirectX.Core;
using HOYORedirectX.Core.Redirect;
using HOYORedirectX.Core.Runtime;
using Microsoft.Win32;

namespace HOYORedirectX.Uninstall;

public partial class App : Application
{
    private static readonly string[] OwnedFiles =
    [
        AppInfo.AppExe,
        AppInfo.StubExe,
        AppInfo.ConfigJsonFile,
        AppInfo.ConfigJsonFile + ".bak",
        AppInfo.LegacyConfigIniFile,
        AppInfo.LegacyConfigIniFile + ".bak",
        AppInfo.LogFile,
        AppInfo.YieldStateFile,
        "HOYORedirectX.Core.dll",
        "HOYORedirectX.dll",
        "HOYORedirectX.deps.json",
        "HOYORedirectX.runtimeconfig.json"
    ];

    protected override void OnStartup(StartupEventArgs e)
    {
        bool silent = e.Args.Any(a =>
            a.Equals("/S", StringComparison.OrdinalIgnoreCase) ||
            a.Equals("/SILENT", StringComparison.OrdinalIgnoreCase));

        string rawDir = AppContext.BaseDirectory;
        string dir = NormalizeDirPreservingDriveRoot(rawDir);

        if (!silent)
        {
            var confirm = MessageBox.Show(
                $"确定要卸载 {AppInfo.ProductName} 吗？\n\n卸载会清除指向本目录的 IFEO 跳转键并恢复官方原生启动。\n目录：{dir}",
                $"卸载 {AppInfo.ProductName}",
                MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes)
            {
                Shutdown(0);
                return;
            }
        }

        bool ok = true;
        try
        {
            KillProcessesInDirectory(dir);

            string stubPath = Path.Combine(dir, AppInfo.StubExe);
            IfeoRedirect.DisableAllPointingTo(stubPath);
            StartupManager.Disable();

            RemoveShortcuts();
            RemoveUninstallEntryIfOwned(dir);
            RemoveOwnedFiles(dir);

            ScheduleSelfDelete(dir);
        }
        catch (Exception ex)
        {
            ok = false;
            if (!silent)
                MessageBox.Show($"卸载过程中发生错误：\n{ex.Message}", AppInfo.ProductName, MessageBoxButton.OK, MessageBoxImage.Error);
        }

        if (ok && !silent)
            MessageBox.Show($"{AppInfo.ProductName} 已卸载完成。", AppInfo.ProductName, MessageBoxButton.OK, MessageBoxImage.Information);

        Shutdown(ok ? 0 : 1);
    }

    private static string NormalizeDirPreservingDriveRoot(string path)
    {
        string full = Path.GetFullPath(path);
        string? root = Path.GetPathRoot(full);
        if (!string.IsNullOrEmpty(root) && string.Equals(full.TrimEnd('\\'), root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            return root;
        return full.TrimEnd('\\');
    }

    private static void KillProcessesInDirectory(string dir)
    {
        string prefix = dir.TrimEnd('\\') + "\\";
        string[] names = [Path.GetFileNameWithoutExtension(AppInfo.AppExe), Path.GetFileNameWithoutExtension(AppInfo.StubExe)];
        foreach (string name in names)
        {
            Process[] procs;
            try { procs = Process.GetProcessesByName(name); } catch { continue; }
            foreach (Process p in procs)
            {
                try
                {
                    if (p.Id == Environment.ProcessId) continue;
                    string? path = p.MainModule?.FileName;
                    if (!string.IsNullOrEmpty(path) && path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        p.Kill();
                        p.WaitForExit(3000);
                    }
                }
                catch { }
                finally { p.Dispose(); }
            }
        }
    }

    private static void RemoveShortcuts()
    {
        try
        {
            string desk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), $"{AppInfo.ProductName}.lnk");
            if (File.Exists(desk)) File.Delete(desk);
        }
        catch { }

        try
        {
            string sm = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), AppInfo.FolderName);
            if (Directory.Exists(sm)) Directory.Delete(sm, recursive: true);
        }
        catch { }
    }

    private static void RemoveUninstallEntryIfOwned(string dir)
    {
        try
        {
            using RegistryKey? k = Registry.LocalMachine.OpenSubKey(AppInfo.UninstallRegSubKey, false);
            string? loc = k?.GetValue("InstallLocation") as string;
            if (!string.IsNullOrEmpty(loc) && IfeoRedirect.SamePath(loc, dir))
            {
                Registry.LocalMachine.DeleteSubKeyTree(AppInfo.UninstallRegSubKey, throwOnMissingSubKey: false);
            }
        }
        catch { }
    }

    private static void RemoveOwnedFiles(string dir)
    {
        foreach (string name in OwnedFiles)
        {
            string p = Path.Combine(dir, name);
            try { if (File.Exists(p)) File.Delete(p); } catch { }
        }
    }

    private static void ScheduleSelfDelete(string dir)
    {
        string self = Path.Combine(dir, AppInfo.UninstallExe);
        string escapedSelf = self.Replace("'", "''");
        string escapedDir = dir.Replace("'", "''");
        string script = $"Start-Sleep -Milliseconds 1200; Remove-Item -LiteralPath '{escapedSelf}' -Force -ErrorAction SilentlyContinue; " +
                        $"if ((Get-ChildItem -LiteralPath '{escapedDir}' -Force -ErrorAction SilentlyContinue | Measure-Object).Count -eq 0) {{ Remove-Item -LiteralPath '{escapedDir}' -Force -ErrorAction SilentlyContinue }}";

        var psi = new ProcessStartInfo("powershell.exe")
        {
            Arguments = $"-NoProfile -WindowStyle Hidden -Command \"{script}\"",
            UseShellExecute = false,
            CreateNoWindow = true
        };
        using Process? _ = Process.Start(psi);
    }
}
