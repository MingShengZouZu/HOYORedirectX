using System.Diagnostics;
using System.Security;
using System.Security.Principal;
using System.Text;
using HOYORedirectX.Core.Logging;

namespace HOYORedirectX.Core.Runtime;

/// <summary>
/// Manages UAC-free elevated auto-start on Windows logon via Task Scheduler (<c>schtasks.exe</c>).
/// Standard HKCU\Run entries are silently blocked by Windows for <c>requireAdministrator</c> executables,
/// whereas a HighestAvailable LogonTrigger task launches cleanly into the system tray with zero UAC prompt.
/// </summary>
public static class StartupManager
{
    public const string TaskName = "HOYORedirectX_AutoStart";
    public const string MinimizedArg = "--minimized";

    public static bool IsEnabled()
    {
        (int exitCode, _) = RunSchtasks($"/QUERY /TN \"{TaskName}\"");
        return exitCode == 0;
    }

    public static (bool Ok, string? Error) Enable(string exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
            return (false, "主程序文件不存在，无法注册开机启动。");

        string fullExe = Path.GetFullPath(exePath);
        string? userId = GetCurrentUserId();
        string xml = BuildTaskXml(fullExe, MinimizedArg, userId);

        string tmpXml = Path.Combine(Path.GetTempPath(), $"hoyoredirectx-task-{Guid.NewGuid():N}.xml");
        try
        {
            // Task Scheduler expects UTF-16 LE XML when declared with encoding="UTF-16"
            File.WriteAllText(tmpXml, xml, Encoding.Unicode);
            (int exitCode, string output) = RunSchtasks($"/CREATE /TN \"{TaskName}\" /XML \"{tmpXml}\" /F");
            if (exitCode == 0)
            {
                AppLog.Info($"已开启开机自启计划任务: {TaskName} -> \"{fullExe}\" {MinimizedArg}");
                return (true, null);
            }

            string err = string.IsNullOrWhiteSpace(output) ? $"schtasks 返回码 {exitCode}" : output.Trim();
            AppLog.Warn($"开启开机自启失败: {err}");
            return (false, err);
        }
        catch (Exception ex)
        {
            AppLog.Warn($"开启开机自启异常: {AppLog.Describe(ex)}");
            return (false, ex.Message);
        }
        finally
        {
            try { if (File.Exists(tmpXml)) File.Delete(tmpXml); } catch { }
        }
    }

    public static (bool Ok, string? Error) Disable()
    {
        if (!IsEnabled())
            return (true, null);

        (int exitCode, string output) = RunSchtasks($"/DELETE /TN \"{TaskName}\" /F");
        if (exitCode == 0)
        {
            AppLog.Info($"已关闭开机自启计划任务: {TaskName}");
            return (true, null);
        }

        string err = string.IsNullOrWhiteSpace(output) ? $"schtasks 返回码 {exitCode}" : output.Trim();
        AppLog.Warn($"关闭开机自启失败: {err}");
        return (false, err);
    }

    public static string BuildTaskXml(string exePath, string arguments, string? userId = null)
    {
        string escapedExe = SecurityElement.Escape(exePath) ?? exePath;
        string escapedArgs = SecurityElement.Escape(arguments) ?? arguments;
        string workDir = Path.GetDirectoryName(exePath) ?? "";
        string escapedWorkDir = SecurityElement.Escape(workDir) ?? workDir;
        string userBlock = !string.IsNullOrWhiteSpace(userId)
            ? $"      <UserId>{SecurityElement.Escape(userId)}</UserId>\r\n"
            : "";
        string triggerUserBlock = !string.IsNullOrWhiteSpace(userId)
            ? $"      <UserId>{SecurityElement.Escape(userId)}</UserId>\r\n"
            : "";

        return
            "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
            "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
            "  <RegistrationInfo>\r\n" +
            "    <Description>HOYORedirectX 开机静默驻留托盘启动任务</Description>\r\n" +
            "  </RegistrationInfo>\r\n" +
            "  <Triggers>\r\n" +
            "    <LogonTrigger>\r\n" +
            "      <Enabled>true</Enabled>\r\n" +
            "      <Delay>PT5S</Delay>\r\n" +
            triggerUserBlock +
            "    </LogonTrigger>\r\n" +
            "  </Triggers>\r\n" +
            "  <Principals>\r\n" +
            "    <Principal id=\"Author\">\r\n" +
            userBlock +
            "      <LogonType>InteractiveToken</LogonType>\r\n" +
            "      <RunLevel>HighestAvailable</RunLevel>\r\n" +
            "    </Principal>\r\n" +
            "  </Principals>\r\n" +
            "  <Settings>\r\n" +
            "    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\r\n" +
            "    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\r\n" +
            "    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\r\n" +
            "    <AllowHardTerminate>true</AllowHardTerminate>\r\n" +
            "    <StartWhenAvailable>true</StartWhenAvailable>\r\n" +
            "    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>\r\n" +
            "    <AllowStartOnDemand>true</AllowStartOnDemand>\r\n" +
            "    <Enabled>true</Enabled>\r\n" +
            "    <Hidden>false</Hidden>\r\n" +
            "    <RunOnlyIfIdle>false</RunOnlyIfIdle>\r\n" +
            "    <WakeToRun>false</WakeToRun>\r\n" +
            "    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>\r\n" +
            "    <Priority>7</Priority>\r\n" +
            "  </Settings>\r\n" +
            "  <Actions Context=\"Author\">\r\n" +
            "    <Exec>\r\n" +
            $"      <Command>{escapedExe}</Command>\r\n" +
            $"      <Arguments>{escapedArgs}</Arguments>\r\n" +
            $"      <WorkingDirectory>{escapedWorkDir}</WorkingDirectory>\r\n" +
            "    </Exec>\r\n" +
            "  </Actions>\r\n" +
            "</Task>\r\n";
    }

    private static string? GetCurrentUserId()
    {
        try
        {
            using WindowsIdentity id = WindowsIdentity.GetCurrent();
            return id.User?.Value; // SID (e.g. S-1-5-21-...) is locale-independent and safe in Task Scheduler XML
        }
        catch
        {
            return null;
        }
    }

    private static (int ExitCode, string Output) RunSchtasks(string arguments)
    {
        try
        {
            string sysDir = Environment.SystemDirectory;
            string schtasks = Path.Combine(sysDir, "schtasks.exe");
            var psi = new ProcessStartInfo(File.Exists(schtasks) ? schtasks : "schtasks.exe", arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using Process? proc = Process.Start(psi);
            if (proc is null) return (-1, "无法启动 schtasks.exe");

            string stdout = proc.StandardOutput.ReadToEnd();
            string stderr = proc.StandardError.ReadToEnd();
            if (!proc.WaitForExit(8000))
            {
                try { proc.Kill(); } catch { }
                return (-2, "schtasks 执行超时");
            }

            string combined = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
            return (proc.ExitCode, combined);
        }
        catch (Exception ex)
        {
            return (-1, ex.Message);
        }
    }
}
