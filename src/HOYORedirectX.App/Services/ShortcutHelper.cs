using System.IO;
using HOYORedirectX.Core.Apps;

namespace HOYORedirectX.App.Services;

/// <summary>
/// Creates a no-IFEO desktop shortcut that invokes stubw.exe --shortcut "&lt;gameExe&gt;",
/// providing a registry-free fallback for environments with strict antivirus rules.
/// </summary>
public static class ShortcutHelper
{
    public static string CreateRedirectShortcut(string stubPath, string gameExePath, string gameDisplayName, string? outputDir = null)
    {
        if (string.IsNullOrWhiteSpace(stubPath) || !File.Exists(stubPath))
            throw new FileNotFoundException("找不到重定向外壳 stubw.exe", stubPath);
        if (string.IsNullOrWhiteSpace(gameExePath) || !File.Exists(gameExePath))
            throw new FileNotFoundException("找不到游戏主程序", gameExePath);

        string dir = string.IsNullOrWhiteSpace(outputDir)
            ? Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)
            : outputDir;
        Directory.CreateDirectory(dir);

        string safeName = SanitizeFileName($"启动 {gameDisplayName} (HOYORedirectX).lnk");
        string lnkPath = Path.Combine(dir, safeName);

        Type? shellType = Type.GetTypeFromProgID("WScript.Shell")
            ?? throw new InvalidOperationException("无法访问 WScript.Shell COM 组件。");
        dynamic shell = Activator.CreateInstance(shellType)
            ?? throw new InvalidOperationException("无法创建 WScript.Shell 实例。");

        dynamic shortcut = shell.CreateShortcut(lnkPath);
        shortcut.TargetPath = Path.GetFullPath(stubPath);
        shortcut.Arguments = $"--shortcut {CommandLineQuoter.Quote(Path.GetFullPath(gameExePath))}";
        shortcut.WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(stubPath)) ?? "";
        shortcut.IconLocation = $"{Path.GetFullPath(gameExePath)},0";
        shortcut.Description = $"通过 HOYORedirectX 流水线启动 {gameDisplayName}（免 IFEO 注册表模式）";
        shortcut.Save();

        return lnkPath;
    }

    private static string SanitizeFileName(string name)
    {
        foreach (char c in Path.GetInvalidFileNameChars())
            name = name.Replace(c, '_');
        return name;
    }
}
