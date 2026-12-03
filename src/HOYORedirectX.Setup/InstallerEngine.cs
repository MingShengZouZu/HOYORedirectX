using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using HOYORedirectX.Core;
using Microsoft.Win32;

namespace HOYORedirectX.Setup;

public static class InstallerEngine
{
    public static bool HasDotNet10DesktopRuntime()
    {
        try
        {
            string sharedDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "dotnet", "shared", "Microsoft.WindowsDesktop.App");
            if (!Directory.Exists(sharedDir)) return false;
            return Directory.GetDirectories(sharedDir, "10.*").Length > 0;
        }
        catch { return true; }
    }

    public static void ValidateTargetDirectory(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir))
            throw new ArgumentException("安装路径不能为空。");

        string full = Path.GetFullPath(dir.Trim().Trim('"'));
        string? root = Path.GetPathRoot(full);
        if (!string.IsNullOrEmpty(root) &&
            string.Equals(full.TrimEnd('\\'), root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"禁止直接安装到磁盘根目录（{full}），请指定子文件夹。");
        }

        string[] forbidden =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.System)
        ];
        foreach (string f in forbidden)
        {
            if (!string.IsNullOrWhiteSpace(f) &&
                string.Equals(full.TrimEnd('\\'), f.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"禁止直接安装到系统保护目录（{full}），请指定子文件夹。");
            }
        }
    }

    public static void Install(string targetDir, bool createStartMenu, bool createDesktop, Action<int, string>? progress)
    {
        ValidateTargetDirectory(targetDir);
        string dir = Path.GetFullPath(targetDir.Trim().Trim('"')).TrimEnd('\\');

        progress?.Invoke(10, "正在停止旧进程…");
        KillProcessesInDirectory(dir);

        string stagingDir = Path.Combine(Path.GetTempPath(), $"HOYORedirectX-stage-{Guid.NewGuid():N}");
        Directory.CreateDirectory(stagingDir);

        try
        {
            progress?.Invoke(30, "正在准备安装文件…");
            ExtractPayload(stagingDir);

            progress?.Invoke(60, "正在写入目标目录…");
            Directory.CreateDirectory(dir);

            foreach (string srcFile in Directory.GetFiles(stagingDir, "*", SearchOption.AllDirectories))
            {
                string rel = Path.GetRelativePath(stagingDir, srcFile);
                string dstFile = Path.Combine(dir, rel);
                string? dstSub = Path.GetDirectoryName(dstFile);
                if (!string.IsNullOrEmpty(dstSub)) Directory.CreateDirectory(dstSub);

                // Preserve existing user config on upgrade
                if ((rel.Equals(AppInfo.ConfigJsonFile, StringComparison.OrdinalIgnoreCase) ||
                     rel.Equals(AppInfo.LegacyConfigIniFile, StringComparison.OrdinalIgnoreCase)) &&
                    File.Exists(dstFile))
                {
                    continue;
                }

                File.Copy(srcFile, dstFile, overwrite: true);
            }

            progress?.Invoke(80, "正在创建快捷方式与卸载信息…");
            string mainExe = Path.Combine(dir, AppInfo.AppExe);
            string uninstExe = Path.Combine(dir, AppInfo.UninstallExe);

            if (createStartMenu)
            {
                string smDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), AppInfo.FolderName);
                Directory.CreateDirectory(smDir);
                CreateShortcut(Path.Combine(smDir, $"{AppInfo.ProductName}.lnk"), mainExe, dir, "启动重定向工具");
                if (File.Exists(uninstExe))
                    CreateShortcut(Path.Combine(smDir, $"卸载 {AppInfo.ProductName}.lnk"), uninstExe, dir, "卸载 HOYORedirectX");
            }

            if (createDesktop)
            {
                string desk = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
                CreateShortcut(Path.Combine(desk, $"{AppInfo.ProductName}.lnk"), mainExe, dir, "启动重定向工具");
            }

            RegisterUninstallEntry(dir, mainExe, uninstExe);
            progress?.Invoke(100, "安装完成！");
        }
        finally
        {
            try { if (Directory.Exists(stagingDir)) Directory.Delete(stagingDir, recursive: true); } catch { }
        }
    }

    private static void ExtractPayload(string stagingDir)
    {
        // 1. Prefer embedded payload.zip resource when packaged as single-exe installer
        Assembly asm = Assembly.GetExecutingAssembly();
        string? resName = asm.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith("payload.zip", StringComparison.OrdinalIgnoreCase));
        if (resName is not null)
        {
            using Stream? s = asm.GetManifestResourceStream(resName);
            if (s is not null)
            {
                using var zip = new ZipArchive(s, ZipArchiveMode.Read);
                zip.ExtractToDirectory(stagingDir, overwriteFiles: true);
                return;
            }
        }

        // 2. Fallback: sibling payload/ directory (used in local dev or unpacked builds)
        string payloadDir = Path.Combine(AppContext.BaseDirectory, "payload");
        if (Directory.Exists(payloadDir))
        {
            foreach (string file in Directory.GetFiles(payloadDir, "*", SearchOption.AllDirectories))
            {
                string rel = Path.GetRelativePath(payloadDir, file);
                string dst = Path.Combine(stagingDir, rel);
                string? sub = Path.GetDirectoryName(dst);
                if (!string.IsNullOrEmpty(sub)) Directory.CreateDirectory(sub);
                File.Copy(file, dst, overwrite: true);
            }
            return;
        }

        throw new FileNotFoundException("未找到安装包内嵌资源 payload.zip 或同级 payload 目录。");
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

    private static void RegisterUninstallEntry(string dir, string mainExe, string uninstExe)
    {
        using RegistryKey? k = Registry.LocalMachine.CreateSubKey(AppInfo.UninstallRegSubKey, true);
        if (k is null) return;
        k.SetValue("DisplayName", AppInfo.ProductName);
        k.SetValue("DisplayVersion", AppInfo.Version);
        k.SetValue("Publisher", AppInfo.ProductName);
        k.SetValue("InstallLocation", dir);
        k.SetValue("DisplayIcon", mainExe);
        k.SetValue("UninstallString", $"\"{uninstExe}\"");
        k.SetValue("QuietUninstallString", $"\"{uninstExe}\" /S");
        k.SetValue("NoModify", 1, RegistryValueKind.DWord);
        k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
    }

    private static void CreateShortcut(string lnkPath, string targetPath, string workDir, string description)
    {
        try
        {
            Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType is null) return;
            dynamic? shell = Activator.CreateInstance(shellType);
            if (shell is null) return;
            dynamic shortcut = shell.CreateShortcut(lnkPath);
            shortcut.TargetPath = targetPath;
            shortcut.WorkingDirectory = workDir;
            shortcut.Description = description;
            shortcut.Save();
        }
        catch { }
    }
}
