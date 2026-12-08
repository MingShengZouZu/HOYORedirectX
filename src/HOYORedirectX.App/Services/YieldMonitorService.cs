using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using HOYORedirectX.Core.Logging;
using HOYORedirectX.Core.Redirect;
using HOYORedirectX.Core.Runtime;

namespace HOYORedirectX.App.Services;

public sealed record YieldTickResult(
    bool IsYielding,
    string RemainingText,
    string? NewlyYieldedParent,
    int YieldedCount,
    bool IsProactive = false,
    int ProactiveGraceSeconds = 0,
    bool JustRestored = false);

/// <summary>
/// Manages both reactive (stub-triggered) and proactive (visible third-party launcher) IFEO auto-yield,
/// countdown / grace-period restoration, and EventId deduplication.
/// </summary>
public sealed class YieldMonitorService(
    string baseDir,
    string stubPath,
    Func<IReadOnlyCollection<string>>? watchedLaunchersProvider = null)
{
    private static readonly TimeSpan ReactiveYieldDuration = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan ProactiveGraceDuration = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan PostHandoffSettleDuration = TimeSpan.FromSeconds(4);

    private string _lastHandledEventId = "";
    private long _lastHandoffEndedUtcTicks;
    private string? _suppressedProactiveProcess;

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out Rect lpRect);

    public bool Initialize()
    {
        YieldState? existing = YieldStateStore.Load(baseDir);
        if (existing is not null && !string.IsNullOrEmpty(existing.EventId))
        {
            _lastHandledEventId = existing.EventId;
            if (existing.IsProactive)
                return existing.YieldedKeys.Count > 0;
            return existing.UntilUtcTicks > DateTime.UtcNow.Ticks;
        }
        return false;
    }

    public YieldTickResult Poll()
    {
        long nowTicks = DateTime.UtcNow.Ticks;
        bool handoffActive = HandoffTracker.IsHandoffInProgress();
        if (handoffActive)
            _lastHandoffEndedUtcTicks = nowTicks;

        YieldState? state = YieldStateStore.Load(baseDir);
        if (state is not null)
        {
            // 1. Non-elevated stub signaled a foreign launch -> GUI removes IFEO for 10m
            if (!state.IsProactive && !string.IsNullOrEmpty(state.EventId) && state.EventId != _lastHandledEventId && state.UntilUtcTicks == 0)
            {
                _lastHandledEventId = state.EventId;
                List<string> removed = IfeoRedirect.DisableAllPointingTo(stubPath);
                if (removed.Count > 0)
                {
                    state.YieldedKeys = removed;
                    state.UntilUtcTicks = nowTicks + ReactiveYieldDuration.Ticks;
                    YieldStateStore.Save(state, baseDir);
                    AppLog.Info($"检测到第三方直启 ({state.ForeignParent})，已让路 10 分钟（暂撤 {removed.Count} 键）");
                    return new(true, "10:00", state.ForeignParent, removed.Count);
                }

                YieldStateStore.Clear(baseDir);
                return new(false, "", null, 0);
            }

            // 2. Active proactive yield (third-party launcher window was opened directly)
            if (state.IsProactive)
            {
                string? visibleLauncher = handoffActive ? state.ProactiveProcessName : FindVisibleWatchedLauncher();
                if (!string.IsNullOrEmpty(visibleLauncher))
                {
                    if (state.UntilUtcTicks != 0 || !string.Equals(state.ProactiveProcessName, visibleLauncher, StringComparison.OrdinalIgnoreCase))
                    {
                        state.UntilUtcTicks = 0;
                        state.ProactiveProcessName = visibleLauncher;
                        state.ForeignParent = visibleLauncher;
                        YieldStateStore.Save(state, baseDir);
                    }
                    return new(true, visibleLauncher, null, state.YieldedKeys.Count, IsProactive: true);
                }

                if (state.UntilUtcTicks == 0)
                {
                    state.UntilUtcTicks = nowTicks + ProactiveGraceDuration.Ticks;
                    YieldStateStore.Save(state, baseDir);
                }

                if (nowTicks >= state.UntilUtcTicks)
                {
                    RestoreYieldedKeys();
                    return new(false, "", null, 0, JustRestored: true);
                }

                int graceSecs = Math.Max(1, (int)Math.Ceiling((state.UntilUtcTicks - nowTicks) / (double)TimeSpan.TicksPerSecond));
                return new(true, $"{graceSecs}s", null, state.YieldedKeys.Count, IsProactive: true, ProactiveGraceSeconds: graceSecs);
            }

            // 3. Active timed yield (either GUI-triggered or elevated stub self-yielded)
            if (state.UntilUtcTicks > 0)
            {
                bool newlyObservedSelfYield = !string.IsNullOrEmpty(state.EventId) && state.EventId != _lastHandledEventId;
                if (newlyObservedSelfYield)
                    _lastHandledEventId = state.EventId;

                if (nowTicks >= state.UntilUtcTicks)
                {
                    RestoreYieldedKeys();
                    return new(false, "", null, 0, JustRestored: true);
                }

                TimeSpan left = TimeSpan.FromTicks(state.UntilUtcTicks - nowTicks);
                return new(
                    true,
                    $"{(int)left.TotalMinutes:D2}:{left.Seconds:D2}",
                    newlyObservedSelfYield ? state.ForeignParent : null,
                    state.YieldedKeys.Count);
            }
        }

        // 4. Proactive check: if user opened a third-party launcher directly (outside handoff),
        //    suspend IFEO *before* they click Launch so DLL/memory injection succeeds on the first try.
        if (!handoffActive && nowTicks >= _lastHandoffEndedUtcTicks + PostHandoffSettleDuration.Ticks)
        {
            string? visibleLauncher = FindVisibleWatchedLauncher();
            if (string.IsNullOrEmpty(visibleLauncher))
            {
                _suppressedProactiveProcess = null;
                return new(false, "", null, 0);
            }

            if (string.Equals(visibleLauncher, _suppressedProactiveProcess, StringComparison.OrdinalIgnoreCase))
                return new(false, "", null, 0);

            List<string> removed = IfeoRedirect.DisableAllPointingTo(stubPath);
            if (removed.Count > 0)
            {
                YieldState proactive = YieldStateStore.CreateProactiveYieldState(visibleLauncher, removed);
                _lastHandledEventId = proactive.EventId;
                YieldStateStore.Save(proactive, baseDir);
                AppLog.Info($"检测到第三方启动器已打开 ({visibleLauncher})，已主动预让路（暂撤 {removed.Count} 键），关闭或最小化后自动恢复");
                return new(true, visibleLauncher, visibleLauncher, removed.Count, IsProactive: true);
            }
        }

        return new(false, "", null, 0);
    }

    public void RestoreYieldedKeys(bool userInitiated = false)
    {
        YieldState? state = YieldStateStore.Load(baseDir);
        if (state is not null)
        {
            if (userInitiated && state.IsProactive && !string.IsNullOrEmpty(state.ProactiveProcessName))
                _suppressedProactiveProcess = state.ProactiveProcessName;

            if (state.YieldedKeys.Count > 0)
            {
                string quotedStub = "\"" + Path.GetFullPath(stubPath) + "\"";
                foreach (string sub in state.YieldedKeys)
                {
                    if (string.IsNullOrEmpty(IfeoRedirect.ReadSubKey(sub)))
                        IfeoRedirect.RestoreSubKey(sub, quotedStub, stubPath);
                }
                AppLog.Info($"让路结束，已恢复 {state.YieldedKeys.Count} 个重定向键");
            }
        }
        YieldStateStore.Clear(baseDir);
    }

    /// <summary>
    /// Called on clean app exit so proactive yield never leaves IFEO permanently disabled.
    /// </summary>
    public void RestoreProactiveYieldOnExit()
    {
        YieldState? state = YieldStateStore.Load(baseDir);
        if (state is not null && state.IsProactive)
            RestoreYieldedKeys();
    }

    private string? FindVisibleWatchedLauncher()
    {
        if (watchedLaunchersProvider is null) return null;
        IReadOnlyCollection<string> names = watchedLaunchersProvider();
        if (names.Count == 0) return null;

        HashSet<int>? candidatePids = null;
        Dictionary<int, string>? pidToName = null;

        foreach (string rawName in names)
        {
            if (string.IsNullOrWhiteSpace(rawName)) continue;
            try
            {
                Process[] procs = Process.GetProcessesByName(rawName);
                foreach (Process p in procs)
                {
                    try
                    {
                        candidatePids ??= [];
                        pidToName ??= [];
                        candidatePids.Add(p.Id);
                        pidToName[p.Id] = p.ProcessName;
                    }
                    catch { }
                    finally { p.Dispose(); }
                }
            }
            catch { }
        }

        if (candidatePids is null || candidatePids.Count == 0)
            return null;

        string? found = null;
        try
        {
            EnumWindows((hWnd, _) =>
            {
                if (!IsWindowVisible(hWnd) || IsIconic(hWnd))
                    return true;

                if (GetWindowThreadProcessId(hWnd, out uint pid) == 0 || !candidatePids.Contains((int)pid))
                    return true;

                if (GetWindowRect(hWnd, out Rect rc))
                {
                    int w = rc.Right - rc.Left;
                    int h = rc.Bottom - rc.Top;
                    if (w >= 120 && h >= 80)
                    {
                        found = pidToName![(int)pid];
                        return false; // stop enumeration
                    }
                }
                return true;
            }, IntPtr.Zero);
        }
        catch { }

        return found;
    }
}
