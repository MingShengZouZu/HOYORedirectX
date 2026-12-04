namespace HOYORedirectX.Core;

/// <summary>
/// Single source of truth for product identity, filenames, and version constants.
/// </summary>
public static class AppInfo
{
    public const string ProductName = "HOYORedirectX";
    public const string DisplayTitle = "HOYORedirectX · 启动重定向";
    public const string FolderName = "HOYORedirectX";
    public const string Version = "2.2.0";
    public const string Repo = "MingShengZouZu/HOYORedirectX";

    public const string AppExe = "HOYORedirectX.exe";
    public const string StubExe = "stubw.exe";
    public const string SetupExe = "HOYORedirectX-Setup.exe";
    public const string UninstallExe = "Uninstall.exe";

    public const string ConfigJsonFile = "config.json";
    public const string LegacyConfigIniFile = "config.ini";
    public const string LogFile = "launch-log.txt";
    public const string YieldStateFile = "yield-state.json";

    public const string UninstallRegSubKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\HOYORedirectX";
    public const string SingleInstanceMutex = @"Local\HOYORedirectX.SingleInstance.v2";
    public const string PipeName = "HOYORedirectX.Ipc.v2";
}
