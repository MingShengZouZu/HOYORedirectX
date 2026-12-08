using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;
using HOYORedirectX.Core.Logging;

namespace HOYORedirectX.Core.Redirect;

public enum IfeoState
{
    Disabled,
    EnabledByUs,
    OwnedByOther
}

public sealed record IfeoStatus(IfeoState State, string? RawValue);

/// <summary>
/// Single authoritative gateway for all Image File Execution Options (IFEO) registry operations.
/// Every write is scoped strictly to direct children of IFEO; every delete checks ownership.
/// </summary>
public static class IfeoRedirect
{
    public const string IfeoBase = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options";

    public static string? SubKeyOf(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return null;
        string? name;
        try
        {
            name = Path.GetFileName(exePath.Trim().Trim('"'));
        }
        catch
        {
            return null;
        }
        if (string.IsNullOrWhiteSpace(name) || name.Contains('\\') || name.Contains('/') || name.Contains(".."))
            return null;
        return IfeoBase + "\\" + name;
    }

    /// <summary>
    /// Validates that <paramref name="subKey"/> is strictly a direct child of <see cref="IfeoBase"/>
    /// with no path traversal or nested subkeys.
    /// </summary>
    public static bool IsValidDirectIfeoSubKey(string? subKey, out string normalizedSubKey)
    {
        normalizedSubKey = "";
        if (string.IsNullOrWhiteSpace(subKey)) return false;

        string s = subKey.Trim();
        if (s.StartsWith(@"HKLM:\", StringComparison.OrdinalIgnoreCase)) s = s[6..];
        else if (s.StartsWith(@"HKEY_LOCAL_MACHINE\", StringComparison.OrdinalIgnoreCase)) s = s[19..];

        string prefix = IfeoBase + "\\";
        if (!s.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;

        string child = s[prefix.Length..];
        if (string.IsNullOrWhiteSpace(child)) return false;
        if (child.Contains('\\') || child.Contains('/') || child.Contains("..")) return false;
        if (!child.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return false;

        normalizedSubKey = prefix + child;
        return true;
    }

    public static string ExtractExecutableToken(string? command)
    {
        if (string.IsNullOrWhiteSpace(command)) return "";
        string s = command.Trim();
        if (s.StartsWith('"'))
        {
            int end = s.IndexOf('"', 1);
            return end > 1 ? s[1..end] : s.Trim('"');
        }
        int exeIdx = s.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (exeIdx >= 0)
        {
            int after = exeIdx + 4;
            if (after == s.Length || char.IsWhiteSpace(s[after]))
                return s[..after];
        }
        int sp = s.IndexOf(' ');
        return sp > 0 ? s[..sp] : s;
    }

    public static string NormalizePath(string? p)
    {
        if (string.IsNullOrWhiteSpace(p)) return "";
        string token = ExtractExecutableToken(p).Trim().Trim('"');
        if (string.IsNullOrEmpty(token)) return "";
        try { return Path.GetFullPath(token).TrimEnd('\\'); }
        catch { return token.TrimEnd('\\'); }
    }

    public static bool SamePath(string? a, string? b)
    {
        string na = NormalizePath(a);
        string nb = NormalizePath(b);
        return na.Length > 0 && string.Equals(na, nb, StringComparison.OrdinalIgnoreCase);
    }

    public static string? Read(string? exePath)
    {
        string? sub = SubKeyOf(exePath);
        return sub is null ? null : ReadSubKey(sub);
    }

    public static string? ReadSubKey(string? subKey)
    {
        if (!IsValidDirectIfeoSubKey(subKey, out string normalized)) return null;
        try
        {
            using RegistryKey? k = Registry.LocalMachine.OpenSubKey(normalized, false);
            string? v = k?.GetValue("Debugger") as string;
            return string.IsNullOrWhiteSpace(v) ? null : v;
        }
        catch (Exception ex)
        {
            AppLog.Warn($"读取 IFEO 失败 ({normalized}): {AppLog.Describe(ex)}");
            return null;
        }
    }

    public static IfeoStatus GetStatus(string? exePath, string? stubPath)
    {
        string? raw = Read(exePath);
        if (string.IsNullOrWhiteSpace(raw))
            return new IfeoStatus(IfeoState.Disabled, null);
        if (!string.IsNullOrWhiteSpace(stubPath) && SamePath(raw, stubPath))
            return new IfeoStatus(IfeoState.EnabledByUs, raw);
        return new IfeoStatus(IfeoState.OwnedByOther, raw);
    }

    /// <summary>
    /// Enables IFEO redirection for <paramref name="exePath"/> pointing to quoted <paramref name="stubPath"/>.
    /// </summary>
    public static bool Enable(string? exePath, string? stubPath)
    {
        if (string.IsNullOrWhiteSpace(stubPath))
        {
            AppLog.Error("启用重定向失败：stub 路径为空");
            return false;
        }
        string? sub = SubKeyOf(exePath);
        if (sub is null)
        {
            AppLog.Error($"启用重定向失败：exe 路径无效 ({exePath ?? "<null>"})");
            return false;
        }

        string quoted = "\"" + Path.GetFullPath(stubPath.Trim().Trim('"')) + "\"";
        return RestoreSubKey(sub, quoted, expectedStubPath: stubPath);
    }

    /// <summary>
    /// Restores a Debugger value strictly under IFEO. When <paramref name="expectedStubPath"/> is supplied,
    /// refuses to write any value that does not resolve to that stub path.
    /// </summary>
    public static bool RestoreSubKey(string? subKey, string? value, string? expectedStubPath = null)
    {
        if (!IsValidDirectIfeoSubKey(subKey, out string normalized))
        {
            AppLog.Error($"拒绝写入非法 IFEO 键: {subKey ?? "<null>"}");
            return false;
        }
        if (string.IsNullOrWhiteSpace(value)) return false;

        if (!string.IsNullOrWhiteSpace(expectedStubPath) && !SamePath(value, expectedStubPath))
        {
            AppLog.Error($"拒绝写入非本程序外壳的值: {value}");
            return false;
        }

        try
        {
            using RegistryKey? k = Registry.LocalMachine.CreateSubKey(normalized, true);
            if (k is null) return false;
            k.SetValue("Debugger", value, RegistryValueKind.String);
            AppLog.Info($"已写入重定向键: {normalized} -> {value}");
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Error($"写入重定向键失败: {normalized}", ex);
            return false;
        }
    }

    /// <summary>
    /// Atomically reads and deletes the Debugger value under <paramref name="subKey"/>.
    /// Returns (Success: false) if deletion fails — never masks a delete failure as success.
    /// </summary>
    public static (bool Success, string? Value) TakeValue(string? subKey)
    {
        if (!IsValidDirectIfeoSubKey(subKey, out string normalized))
            return (false, null);

        try
        {
            using RegistryKey? k = Registry.LocalMachine.OpenSubKey(normalized, true);
            if (k is null) return (true, null);

            string? v = k.GetValue("Debugger") as string;
            if (string.IsNullOrWhiteSpace(v)) return (true, null);

            k.DeleteValue("Debugger", throwOnMissingValue: false);
            return (true, v);
        }
        catch (Exception ex)
        {
            AppLog.Error($"摘除 IFEO 键失败: {normalized}", ex);
            return (false, null);
        }
    }

    public static bool Disable(string? exePath, string? stubPath)
    {
        string? sub = SubKeyOf(exePath);
        return sub is null || DisableSubKey(sub, stubPath);
    }

    public static bool DisableSubKey(string? subKey, string? stubPath)
    {
        if (!IsValidDirectIfeoSubKey(subKey, out string normalized)) return false;
        try
        {
            using RegistryKey? k = Registry.LocalMachine.OpenSubKey(normalized, true);
            if (k is null) return true;
            string? cur = k.GetValue("Debugger") as string;
            if (string.IsNullOrWhiteSpace(cur)) return true;
            if (!SamePath(cur, stubPath))
            {
                AppLog.Warn($"跳过移除：Debugger 不指向本程序 ({cur})");
                return false;
            }
            k.DeleteValue("Debugger", false);
            AppLog.Info($"已关闭重定向: {normalized}");
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Error($"关闭重定向失败: {normalized}", ex);
            return false;
        }
    }

    /// <summary>
    /// Disables every IFEO Debugger entry across the system that points to <paramref name="stubPath"/>.
    /// Returns the list of removed subkeys.
    /// </summary>
    public static List<string> DisableAllPointingTo(string? stubPath)
    {
        var removed = new List<string>();
        if (string.IsNullOrWhiteSpace(stubPath)) return removed;

        try
        {
            using RegistryKey? root = Registry.LocalMachine.OpenSubKey(IfeoBase, false);
            if (root is null) return removed;

            foreach (string name in root.GetSubKeyNames())
            {
                string sub = IfeoBase + "\\" + name;
                try
                {
                    string? cur;
                    using (RegistryKey? ro = Registry.LocalMachine.OpenSubKey(sub, false))
                    {
                        cur = ro?.GetValue("Debugger") as string;
                    }

                    if (!string.IsNullOrWhiteSpace(cur) && SamePath(cur, stubPath))
                    {
                        using RegistryKey? rw = Registry.LocalMachine.OpenSubKey(sub, true);
                        rw?.DeleteValue("Debugger", false);
                        removed.Add(sub);
                        AppLog.Info($"已批量关闭重定向: {sub}");
                    }
                }
                catch (Exception ex)
                {
                    AppLog.Warn($"检查/移除 {sub} 失败: {AppLog.Describe(ex)}");
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("扫描 IFEO 失败", ex);
        }
        return removed;
    }

    /// <summary>
    /// Removes dangling Debugger entries pointing to a missing stubw.exe (only touches entries whose executable file no longer exists).
    /// Extracts the executable token first so third-party debuggers with arguments are not misidentified.
    /// </summary>
    public static bool RemoveDangling(string? exePath)
    {
        string? sub = SubKeyOf(exePath);
        if (sub is null) return false;
        try
        {
            using RegistryKey? k = Registry.LocalMachine.OpenSubKey(sub, true);
            string? raw = k?.GetValue("Debugger") as string;
            if (string.IsNullOrWhiteSpace(raw)) return false;

            string token = ExtractExecutableToken(raw);
            if (string.IsNullOrWhiteSpace(token) || File.Exists(token)) return false;

            k!.DeleteValue("Debugger", false);
            AppLog.Info($"已清理失效跳转键: {sub} (原值 {raw})");
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Warn($"清理失效键失败 ({sub}): {AppLog.Describe(ex)}");
            return false;
        }
    }
}

/// <summary>
/// Cross-process mutex serializing IFEO remove/restore operations per target subkey.
/// </summary>
public sealed class CrossProcessIfeoLock : IDisposable
{
    private readonly Mutex _mutex;
    private bool _acquired;

    private CrossProcessIfeoLock(Mutex mutex, bool acquired)
    {
        _mutex = mutex;
        _acquired = acquired;
    }

    public static CrossProcessIfeoLock? Acquire(string subKey, TimeSpan timeout)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(subKey.ToLowerInvariant()));
        string suffix = Convert.ToHexString(hash, 0, 8);
        Mutex? mutex = null;
        try
        {
            mutex = new Mutex(false, @"Global\HOYORedirectX.IFEO." + suffix);
        }
        catch
        {
            mutex = new Mutex(false, @"Local\HOYORedirectX.IFEO." + suffix);
        }

        try
        {
            bool ok = mutex.WaitOne(timeout);
            if (!ok)
            {
                mutex.Dispose();
                return null;
            }
            return new CrossProcessIfeoLock(mutex, true);
        }
        catch (AbandonedMutexException)
        {
            // Previous holder crashed; we now safely own the mutex.
            return new CrossProcessIfeoLock(mutex, true);
        }
        catch
        {
            mutex.Dispose();
            return null;
        }
    }

    public void Dispose()
    {
        if (_acquired)
        {
            _acquired = false;
            try { _mutex.ReleaseMutex(); } catch { }
        }
        _mutex.Dispose();
    }
}
