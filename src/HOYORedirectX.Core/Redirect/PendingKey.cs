using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HOYORedirectX.Core.Config;
using HOYORedirectX.Core.Logging;

namespace HOYORedirectX.Core.Redirect;

public sealed class PendingNote
{
    public string SubKey { get; set; } = "";
    public string Value { get; set; } = "";
    public int OwnerPid { get; set; }
    public long OwnerStartUtcTicks { get; set; }
}

/// <summary>
/// Crash-recovery note written when a stub removes an IFEO Debugger value and deleted once restored.
/// Stored in admin-protected ProgramData by default and verified against owner PID + expected stub path
/// so low-privilege processes cannot abuse recovery to write arbitrary HKLM keys, and active stubs
/// are never prematurely interrupted.
/// </summary>
public static class PendingKey
{
    private static string? _overrideDir;

    public static string DirectoryPath
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(_overrideDir)) return _overrideDir;
            string progData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            if (string.IsNullOrWhiteSpace(progData)) progData = AppContext.BaseDirectory;
            return Path.Combine(progData, AppInfo.FolderName, "pending");
        }
    }

    /// <summary>Allows unit tests to isolate pending notes to a temporary folder.</summary>
    public static void SetDirectoryForTests(string? path) => _overrideDir = path;

    public static string FileFor(string subKey)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes((subKey ?? "").ToLowerInvariant()));
        string name = Convert.ToHexString(hash, 0, 8).ToLowerInvariant();
        return Path.Combine(DirectoryPath, $"pending-{name}.json");
    }

    public static void Write(string subKey, string value)
    {
        if (!IfeoRedirect.IsValidDirectIfeoSubKey(subKey, out string normalized)) return;
        if (string.IsNullOrWhiteSpace(value)) return;

        try
        {
            Directory.CreateDirectory(DirectoryPath);
            using Process me = Process.GetCurrentProcess();
            var note = new PendingNote
            {
                SubKey = normalized,
                Value = value,
                OwnerPid = me.Id,
                OwnerStartUtcTicks = SafeStartTicks(me)
            };
            string json = JsonSerializer.Serialize(note, AppJsonContext.Default.PendingNote);
            File.WriteAllText(FileFor(normalized), json, Encoding.UTF8);
        }
        catch (Exception ex)
        {
            AppLog.Warn($"写入崩溃便签失败: {AppLog.Describe(ex)}");
        }
    }

    public static void Complete(string subKey)
    {
        try
        {
            string p = FileFor(subKey);
            if (File.Exists(p)) File.Delete(p);
        }
        catch { }
    }

    /// <summary>
    /// Recovers orphaned IFEO keys whose owning stub process has already exited.
    /// Rejects any note targeting a non-IFEO key or pointing to a path other than <paramref name="expectedStubPath"/>.
    /// </summary>
    public static int RecoverAll(string expectedStubPath, Func<string, string?>? readKey = null, Func<string, string, bool>? restoreKey = null)
    {
        if (string.IsNullOrWhiteSpace(expectedStubPath)) return 0;

        readKey ??= IfeoRedirect.ReadSubKey;
        restoreKey ??= (sub, val) => IfeoRedirect.RestoreSubKey(sub, val, expectedStubPath);

        int recovered = 0;
        try
        {
            if (!Directory.Exists(DirectoryPath)) return 0;

            foreach (string file in Directory.GetFiles(DirectoryPath, "pending-*.json"))
            {
                try
                {
                    string json = File.ReadAllText(file, Encoding.UTF8);
                    PendingNote? note = JsonSerializer.Deserialize(json, AppJsonContext.Default.PendingNote);
                    if (note is null)
                    {
                        File.Delete(file);
                        continue;
                    }

                    // Do not interrupt a live stub that is currently in the middle of a handoff!
                    if (IsOwnerAlive(note.OwnerPid, note.OwnerStartUtcTicks))
                        continue;

                    if (!IfeoRedirect.IsValidDirectIfeoSubKey(note.SubKey, out string normalized) ||
                        !IfeoRedirect.SamePath(note.Value, expectedStubPath))
                    {
                        AppLog.Warn($"[recover] 忽略并删除非法便签: {note.SubKey} -> {note.Value}");
                        File.Delete(file);
                        continue;
                    }

                    string? current = readKey(normalized);
                    if (string.IsNullOrWhiteSpace(current))
                    {
                        if (restoreKey(normalized, note.Value))
                        {
                            recovered++;
                            AppLog.Info($"[recover] 已恢复崩溃残留键: {normalized} -> {note.Value}");
                        }
                    }
                    else
                    {
                        AppLog.Info($"[recover] 键 {normalized} 已有值，清理便签");
                    }

                    File.Delete(file);
                }
                catch (Exception ex)
                {
                    AppLog.Warn($"[recover] 处理便签失败 ({file}): {AppLog.Describe(ex)}");
                }
            }
        }
        catch { }
        return recovered;
    }

    internal static bool IsOwnerAlive(int pid, long expectedStartTicks)
    {
        if (pid <= 0) return false;
        try
        {
            using Process p = Process.GetProcessById(pid);
            if (p.HasExited) return false;
            if (expectedStartTicks > 0)
            {
                long actual = SafeStartTicks(p);
                if (actual > 0 && Math.Abs(actual - expectedStartTicks) > TimeSpan.FromSeconds(2).Ticks)
                    return false; // PID was reused by a different process
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static long SafeStartTicks(Process p)
    {
        try { return p.StartTime.ToUniversalTime().Ticks; }
        catch { return 0; }
    }
}
