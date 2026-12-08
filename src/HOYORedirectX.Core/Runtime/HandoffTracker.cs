using System.Diagnostics;
using System.Text;
using System.Text.Json;
using HOYORedirectX.Core.Config;
using HOYORedirectX.Core.Logging;

namespace HOYORedirectX.Core.Runtime;

public sealed class YieldState
{
    public string EventId { get; set; } = "";
    public long DetectedUtcTicks { get; set; }
    public long UntilUtcTicks { get; set; }
    public string ForeignParent { get; set; } = "";
    public List<string> YieldedKeys { get; set; } = [];
    public bool IsProactive { get; set; }
    public string ProactiveProcessName { get; set; } = "";
}

/// <summary>
/// Tracks active stub handoff windows without relying on shared log file timestamps,
/// and manages structured yield-state persistence decoupled from launch-log.txt.
/// </summary>
public static class HandoffTracker
{
    private const string GlobalHandoffEvent = @"Global\HOYORedirectX.HandoffActive";
    private const string LocalHandoffEvent = @"Local\HOYORedirectX.HandoffActive";
    private const string GlobalYieldRestoreEvent = @"Global\HOYORedirectX.YieldRestoreActive";
    private const string LocalYieldRestoreEvent = @"Local\HOYORedirectX.YieldRestoreActive";

    /// <summary>
    /// Held by stubw.exe during the active IFEO handoff window so the GUI never flickers.
    /// </summary>
    public static IDisposable? EnterHandoffScope() => EnterNamedScope(GlobalHandoffEvent, LocalHandoffEvent);

    /// <summary>
    /// Held by the background <c>stubw.exe --yield-restore</c> waiter so <see cref="IsHandoffInProgress"/>
    /// does not misclassify the lightweight timer process as an active game launch handoff.
    /// </summary>
    public static IDisposable? EnterYieldRestoreScope() => EnterNamedScope(GlobalYieldRestoreEvent, LocalYieldRestoreEvent);

    private static IDisposable? EnterNamedScope(string globalName, string localName)
    {
        EventWaitHandle? handle = null;
        try
        {
            handle = new EventWaitHandle(true, EventResetMode.ManualReset, globalName);
            handle.Set();
            return new Scope(handle);
        }
        catch
        {
            handle?.Dispose();
            try
            {
                handle = new EventWaitHandle(true, EventResetMode.ManualReset, localName);
                handle.Set();
                return new Scope(handle);
            }
            catch
            {
                handle?.Dispose();
                return null;
            }
        }
    }

    public static bool IsHandoffInProgress()
    {
        if (IsSignalSet(GlobalHandoffEvent) || IsSignalSet(LocalHandoffEvent))
            return true;

        if (IsSignalSet(GlobalYieldRestoreEvent) || IsSignalSet(LocalYieldRestoreEvent))
            return false;

        string stubName = Path.GetFileNameWithoutExtension(AppInfo.StubExe);
        try
        {
            Process[] procs = Process.GetProcessesByName(stubName);
            bool any = procs.Length > 0;
            foreach (Process p in procs) p.Dispose();
            return any;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsSignalSet(string name)
    {
        try
        {
            if (!EventWaitHandle.TryOpenExisting(name, out EventWaitHandle? ev)) return false;
            using (ev)
            {
                return ev.WaitOne(0);
            }
        }
        catch
        {
            return false;
        }
    }

    private sealed class Scope(EventWaitHandle handle) : IDisposable
    {
        private bool _disposed;
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { handle.Reset(); } catch { }
            handle.Dispose();
        }
    }
}

/// <summary>
/// Persists structured foreign-launch yield events in yield-state.json (completely isolated from launch-log.txt).
/// </summary>
public static class YieldStateStore
{
    public static string GetPath(string? baseDir = null)
    {
        string dir = string.IsNullOrWhiteSpace(baseDir)
            ? AppContext.BaseDirectory.TrimEnd('\\')
            : baseDir.TrimEnd('\\');
        return Path.Combine(dir, AppInfo.YieldStateFile);
    }

    public static void SignalForeignLaunch(string foreignParent, string? baseDir = null)
    {
        var state = new YieldState
        {
            EventId = Guid.NewGuid().ToString("N"),
            DetectedUtcTicks = DateTime.UtcNow.Ticks,
            UntilUtcTicks = 0,
            ForeignParent = foreignParent ?? ""
        };
        Save(state, baseDir);
    }

    public static YieldState CreateSelfYieldState(string foreignParent, List<string> yieldedKeys, TimeSpan duration)
    {
        long now = DateTime.UtcNow.Ticks;
        return new YieldState
        {
            EventId = Guid.NewGuid().ToString("N"),
            DetectedUtcTicks = now,
            UntilUtcTicks = now + duration.Ticks,
            ForeignParent = foreignParent ?? "",
            YieldedKeys = yieldedKeys
        };
    }

    public static YieldState CreateProactiveYieldState(string launcherProcessName, List<string> yieldedKeys)
    {
        return new YieldState
        {
            EventId = Guid.NewGuid().ToString("N"),
            DetectedUtcTicks = DateTime.UtcNow.Ticks,
            UntilUtcTicks = 0,
            ForeignParent = launcherProcessName ?? "",
            YieldedKeys = yieldedKeys,
            IsProactive = true,
            ProactiveProcessName = launcherProcessName ?? ""
        };
    }

    /// <summary>
    /// Any non-shortcut launch whose parent is not the official launcher is treated as a foreign launch
    /// that should trigger auto-yield (even when the third-party launcher passes -screen-* / -monitor args).
    /// </summary>
    public static bool ShouldTriggerForeignYield(bool shortcutMode, bool parentIsLauncher) =>
        !shortcutMode && !parentIsLauncher;

    public static YieldState? Load(string? baseDir = null)
    {
        string path = GetPath(baseDir);
        if (!File.Exists(path)) return null;
        try
        {
            string json = File.ReadAllText(path, Encoding.UTF8);
            return JsonSerializer.Deserialize(json, AppJsonContext.Default.YieldState);
        }
        catch (Exception ex)
        {
            AppLog.Warn($"读取 yield-state 失败: {AppLog.Describe(ex)}");
            return null;
        }
    }

    public static void Save(YieldState state, string? baseDir = null)
    {
        string path = GetPath(baseDir);
        try
        {
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string tmp = path + $".{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
            string json = JsonSerializer.Serialize(state, AppJsonContext.Default.YieldState);
            File.WriteAllText(tmp, json, Encoding.UTF8);
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception ex)
        {
            AppLog.Warn($"写入 yield-state 失败: {AppLog.Describe(ex)}");
        }
    }

    public static void Clear(string? baseDir = null)
    {
        string path = GetPath(baseDir);
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
