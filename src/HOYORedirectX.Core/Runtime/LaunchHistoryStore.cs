using System.Text;
using System.Text.Json;
using HOYORedirectX.Core.Config;
using HOYORedirectX.Core.Logging;

namespace HOYORedirectX.Core.Runtime;

public sealed class LaunchHistoryRecord
{
    public long TimestampUtcTicks { get; set; }
    public string GameId { get; set; } = "";
    public string GameName { get; set; } = "";
    public string ProfileName { get; set; } = "";
    public string Route { get; set; } = "";
    public string ParentProcess { get; set; } = "";
    public bool Succeeded { get; set; }
    public int DurationMs { get; set; }
    public string Summary { get; set; } = "";
}

/// <summary>
/// Persists a capped timeline (latest 50 entries) of structured launch events in launch-history.json.
/// </summary>
public static class LaunchHistoryStore
{
    private const string FileName = "launch-history.json";
    private const int MaxEntries = 50;
    private static readonly object Gate = new();

    public static string GetPath(string? baseDir = null)
    {
        string dir = string.IsNullOrWhiteSpace(baseDir)
            ? AppContext.BaseDirectory.TrimEnd('\\')
            : baseDir.TrimEnd('\\');
        return Path.Combine(dir, FileName);
    }

    public static List<LaunchHistoryRecord> Load(string? baseDir = null)
    {
        string path = GetPath(baseDir);
        if (!File.Exists(path)) return [];
        try
        {
            string json = File.ReadAllText(path, Encoding.UTF8);
            return JsonSerializer.Deserialize(json, AppJsonContext.Default.ListLaunchHistoryRecord) ?? [];
        }
        catch (Exception ex)
        {
            AppLog.Warn($"读取启动历史失败: {AppLog.Describe(ex)}");
            return [];
        }
    }

    public static void Append(LaunchHistoryRecord record, string? baseDir = null)
    {
        lock (Gate)
        {
            try
            {
                List<LaunchHistoryRecord> list = Load(baseDir);
                list.Insert(0, record);
                if (list.Count > MaxEntries)
                    list.RemoveRange(MaxEntries, list.Count - MaxEntries);

                string path = GetPath(baseDir);
                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                string tmp = path + $".{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
                string json = JsonSerializer.Serialize(list, AppJsonContext.Default.ListLaunchHistoryRecord);
                File.WriteAllText(tmp, json, Encoding.UTF8);
                File.Move(tmp, path, overwrite: true);
            }
            catch (Exception ex)
            {
                AppLog.Warn($"写入启动历史失败: {AppLog.Describe(ex)}");
            }
        }
    }

    public static void Clear(string? baseDir = null)
    {
        lock (Gate)
        {
            string path = GetPath(baseDir);
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }
}
