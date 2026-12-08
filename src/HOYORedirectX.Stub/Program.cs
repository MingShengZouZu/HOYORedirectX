using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using HOYORedirectX.Core;
using HOYORedirectX.Core.Apps;
using HOYORedirectX.Core.Config;
using HOYORedirectX.Core.Detection;
using HOYORedirectX.Core.Games;
using HOYORedirectX.Core.Logging;
using HOYORedirectX.Core.Redirect;
using HOYORedirectX.Core.Runtime;

namespace HOYORedirectX.Stub;

internal static class Program
{
    private const string RecursionGuardEnv = "HOYOREDIRECTX_FORWARD_GUARD";
    private static readonly string BaseDir = AppContext.BaseDirectory.TrimEnd('\\');
    private static readonly string SelfExePath = Path.Combine(BaseDir, AppInfo.StubExe);

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessBasicInformation
    {
        public IntPtr Reserved1;
        public IntPtr PebBaseAddress;
        public IntPtr Reserved2_0;
        public IntPtr Reserved2_1;
        public IntPtr UniqueProcessId;
        public IntPtr InheritedFromUniqueProcessId;
    }

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(
        IntPtr processHandle, int processInformationClass,
        ref ProcessBasicInformation processInformation, int processInformationLength, out int returnLength);

    [STAThread]
    private static void Main(string[] args)
    {
        AppLog.Init(BaseDir);

        // 0. Detached background yield-restore waiter (--yield-restore <eventId>)
        if (args.Length >= 2 && string.Equals(args[0], "--yield-restore", StringComparison.OrdinalIgnoreCase))
        {
            RunYieldRestoreWaiter(args[1]);
            return;
        }

        var sw = Stopwatch.StartNew();

        // 1. Recursion guard
        int ppid = GetParentPid();
        string parentName = GetProcessName(ppid);
        if (string.Equals(Environment.GetEnvironmentVariable(RecursionGuardEnv), "1", StringComparison.Ordinal) ||
            string.Equals(parentName, Path.GetFileNameWithoutExtension(AppInfo.StubExe), StringComparison.OrdinalIgnoreCase))
        {
            AppLog.Error($"[stub] 检测到递归调用 (parent={parentName}({ppid}))，中止以防死循环");
            return;
        }

        // 2. Shortcut mode (--shortcut <gameExe> [gameArgs...]) — registry-free fallback
        bool shortcutMode = args.Length >= 2 && string.Equals(args[0], "--shortcut", StringComparison.OrdinalIgnoreCase);
        string[] effectiveArgs = shortcutMode ? args[1..] : args;

        if (!shortcutMode)
            PendingKey.RecoverAll(SelfExePath);

        bool elevated = IsElevated();
        string? target = effectiveArgs.Length > 0 ? effectiveArgs[0] : null;
        string? subKey = target is not null ? IfeoRedirect.SubKeyOf(target) : null;

        bool fromThirdPartyLauncher = !shortcutMode && effectiveArgs.Any(a =>
            a.StartsWith("-screen-", StringComparison.OrdinalIgnoreCase) ||
            a.StartsWith("login_auth_ticket=", StringComparison.OrdinalIgnoreCase) ||
            a.StartsWith("-monitor", StringComparison.OrdinalIgnoreCase));

        AppLog.Info(
            $"stub v{AppInfo.Version} pid={Environment.ProcessId} parent={parentName}({ppid}) " +
            $"shortcut={shortcutMode} elevated={elevated} fromThirdParty={fromThirdPartyLauncher} " +
            $"argc={effectiveArgs.Length} args={string.Join(" || ", effectiveArgs)}");

        if (string.IsNullOrWhiteSpace(target))
        {
            AppLog.Info("  -> no target argument, exiting");
            return;
        }

        bool parentIsLauncher = IsLauncherName(parentName);
        bool launcherRequest = shortcutMode || (!fromThirdPartyLauncher && parentIsLauncher);

        var config = new ConfigService(BaseDir);
        config.Load();

        GameProfile? profile = GameCatalog.FindByExe(target, config.Data.CustomGames);
        string gameId = profile?.Id ?? config.Data.SelectedGameId;
        string gameDisplayName = profile?.DisplayName ?? Path.GetFileNameWithoutExtension(target);
        string gameProcName = Path.GetFileNameWithoutExtension(target);

        GameConfigData gameCfg = config.Data.GetOrCreateGame(gameId);
        LaunchProfilePreset preset = gameCfg.EnsureActiveProfile(profile?.DefaultTarget ?? "");

        List<TargetEntry> before = [];
        List<TargetEntry> after = [];
        List<TargetEntry> onExit = [];
        foreach (TargetEntry t in preset.Targets)
        {
            if (t is null || !t.Enabled || string.IsNullOrWhiteSpace(t.Path)) continue;
            switch (t.EffectiveTiming)
            {
                case TargetTiming.AfterGame: after.Add(t); break;
                case TargetTiming.OnGameExit: onExit.Add(t); break;
                default: before.Add(t); break;
            }
        }

        AppLog.Info($"  -> game={gameId} profile={preset.Name} before={before.Count} after={after.Count} onExit={onExit.Count}");

        string route;
        bool ok;
        string summary;

        if (!launcherRequest)
        {
            route = "forward";
            if (YieldStateStore.ShouldTriggerForeignYield(shortcutMode, parentIsLauncher))
            {
                TryYieldForForeignLaunch(parentName, elevated);
                route = "foreign-yield";
            }
            (ok, summary) = Forward(effectiveArgs, elevated, subKey, after, onExit, [], gameProcName, config.Data.AfterTimeoutSec, skipIfeo: false);
        }
        else
        {
            LaunchMode mode = config.Data.EffectiveLaunchMode(gameId);
            AppLog.Info($"  -> launchMode={mode}");

            if (mode == LaunchMode.BySelf)
            {
                route = shortcutMode ? "shortcut-self" : "self";
                using StealthWindowCloaker? stealthBefore = before.Count > 0 ? StealthWindowCloaker.TryStart(before) : null;
                List<TrackedTarget> trackedBefore = before.Count > 0 ? StartAll(before, "before") : [];
                (ok, summary) = Forward(effectiveArgs, elevated, subKey, after, onExit, trackedBefore, gameProcName, config.Data.AfterTimeoutSec, skipIfeo: false, stealthBefore: stealthBefore);
            }
            else if (before.Count == 0)
            {
                route = shortcutMode ? "shortcut-direct" : "direct";
                (ok, summary) = Forward(effectiveArgs, elevated, subKey, after, onExit, [], gameProcName, config.Data.AfterTimeoutSec, skipIfeo: false);
            }
            else
            {
                route = shortcutMode ? "shortcut-launcher" : "launcher";
                (ok, summary) = RunLauncher(subKey, elevated, before, after, onExit, gameProcName, config.Data.AfterTimeoutSec, skipIfeo: false);
            }
        }

        sw.Stop();
        LaunchHistoryStore.Append(new LaunchHistoryRecord
        {
            TimestampUtcTicks = DateTime.UtcNow.Ticks,
            GameId = gameId,
            GameName = gameDisplayName,
            ProfileName = preset.Name,
            Route = route,
            ParentProcess = parentName,
            Succeeded = ok,
            DurationMs = (int)Math.Min(int.MaxValue, sw.ElapsedMilliseconds),
            Summary = summary
        }, BaseDir);
    }

    private static (bool Ok, string Summary) RunLauncher(
        string? subKey, bool elevated, List<TargetEntry> before, List<TargetEntry> after, List<TargetEntry> onExit,
        string gameProcName, int timeoutSec, bool skipIfeo)
    {
        using IDisposable? handoffScope = HandoffTracker.EnterHandoffScope();
        HashSet<int> preExistingPids = SnapshotPids(gameProcName);

        string? saved = null;
        bool removed = false;

        try
        {
            if (!skipIfeo && subKey is not null)
            {
                if (!RemoveDebuggerSafe(subKey, elevated, out saved))
                {
                    AppLog.Warn("  -> abort: cannot bypass IFEO");
                    return (false, "无法绕过 IFEO（权限不足或锁超时）");
                }
                removed = saved is not null;
            }

            using StealthWindowCloaker? stealth = StealthWindowCloaker.TryStart(before);
            List<TrackedTarget> toClose = StartAll(before, "before");

            int? realPid = WaitForNewGame(gameProcName, timeoutSec, preExistingPids);

            if (removed && subKey is not null)
            {
                RestoreDebuggerSafe(subKey, saved!);
                removed = false;
            }

            if (realPid is null)
            {
                stealth?.RestoreVisible();
                AppLog.Warn($"  -> TIMEOUT: waited {timeoutSec}s, game never appeared");
                return (false, $"已拉起 {before.Count} 个前置项，但等待游戏超时 ({timeoutSec}s)");
            }

            stealth?.FinishAndCloseToTray();
            AppLog.Info($"  -> real {gameProcName}.exe detected pid={realPid.Value}");

            if (after.Count > 0)
                toClose.AddRange(StartAll(after, "after", defaultDelaySec: 3));

            if (onExit.Count > 0 || toClose.Count > 0)
            {
                AppLog.Info($"  -> waiting for game pid={realPid.Value} to exit (close={toClose.Count}, onExit={onExit.Count})");
                WaitForProcessExit(realPid.Value);
                if (toClose.Count > 0) CloseTrackedTargets(toClose);
                if (onExit.Count > 0) StartAll(onExit, "onExit");
            }

            AppLog.Info("  -> handoff done, exiting");
            return (true, $"交接成功 (前:{before.Count} 后:{after.Count} 收尾:{toClose.Count + onExit.Count})");
        }
        finally
        {
            if (removed && subKey is not null && saved is not null)
                RestoreDebuggerSafe(subKey, saved);
        }
    }

    private static (bool Ok, string Summary) Forward(
        string[] args, bool elevated, string? subKey, List<TargetEntry> after, List<TargetEntry> onExit,
        List<TrackedTarget> trackedBefore, string gameProcName, int timeoutSec, bool skipIfeo,
        StealthWindowCloaker? stealthBefore = null)
    {
        string exe = args[0];
        if (!skipIfeo) subKey ??= IfeoRedirect.SubKeyOf(exe);

        string rest = args.Length > 1 ? CommandLineQuoter.Join(args[1..]) : "";

        using IDisposable? handoffScope = HandoffTracker.EnterHandoffScope();
        HashSet<int> preExistingPids = SnapshotPids(gameProcName);

        string? saved = null;
        if (!skipIfeo && subKey is not null && !RemoveDebuggerSafe(subKey, elevated, out saved))
        {
            AppLog.Warn("  -> cannot bypass IFEO, abort launch");
            return (false, "无法摘除 IFEO 键，已中止转发");
        }

        int? startedPid = null;
        try
        {
            var psi = new ProcessStartInfo(exe)
            {
                Arguments = rest,
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(exe) ?? ""
            };
            psi.EnvironmentVariables[RecursionGuardEnv] = "1";
            using Process? started = Process.Start(psi);
            startedPid = started?.Id;
            stealthBefore?.FinishAndCloseToTray();
            AppLog.Info($"  -> real exe started pid={startedPid} args={rest}");
        }
        catch (Exception ex)
        {
            AppLog.Error("  -> forward error", ex);
            return (false, $"启动游戏失败: {ex.Message}");
        }
        finally
        {
            if (!skipIfeo && subKey is not null && saved is not null)
                RestoreDebuggerSafe(subKey, saved);
        }

        if (after.Count == 0 && onExit.Count == 0 && trackedBefore.Count == 0)
            return (true, "已直启游戏");

        int? realPid = startedPid ?? WaitForNewGame(gameProcName, timeoutSec, preExistingPids);
        if (realPid is null)
        {
            AppLog.Warn("  -> give up waiting for game, skip after/onExit targets");
            return (true, "游戏已启动，但未捕获到后续目标所需进程");
        }

        List<TrackedTarget> toClose = [.. trackedBefore];
        if (after.Count > 0)
            toClose.AddRange(StartAll(after, "after", defaultDelaySec: 3));

        if (onExit.Count > 0 || toClose.Count > 0)
        {
            AppLog.Info($"  -> waiting for game pid={realPid.Value} to exit (close={toClose.Count}, onExit={onExit.Count})");
            WaitForProcessExit(realPid.Value);
            if (toClose.Count > 0) CloseTrackedTargets(toClose);
            if (onExit.Count > 0) StartAll(onExit, "onExit");
        }

        return (true, $"已启动游戏 (后:{after.Count} 收尾:{toClose.Count + onExit.Count})");
    }

    private static bool RemoveDebuggerSafe(string subKey, bool elevated, out string? saved)
    {
        saved = null;
        using CrossProcessIfeoLock? mtx = CrossProcessIfeoLock.Acquire(subKey, TimeSpan.FromSeconds(30));
        if (mtx is null)
        {
            AppLog.Warn("  -> timed out waiting for cross-process IFEO lock");
            return false;
        }

        string? current = IfeoRedirect.ReadSubKey(subKey);
        if (current is null)
        {
            AppLog.Info("  -> no IFEO Debugger value present, proceeding");
            return true;
        }

        if (!elevated)
        {
            AppLog.Warn("  -> NOT elevated, cannot remove IFEO");
            return false;
        }

        var (success, taken) = IfeoRedirect.TakeValue(subKey);
        if (!success)
        {
            AppLog.Error("  -> IFEO TakeValue failed; aborting to prevent recursion");
            return false;
        }

        if (taken is null) return true;

        saved = taken;
        PendingKey.Write(subKey, saved);
        AppLog.Info("  -> IFEO Debugger removed");
        return true;
    }

    private static void RestoreDebuggerSafe(string subKey, string saved)
    {
        using CrossProcessIfeoLock? mtx = CrossProcessIfeoLock.Acquire(subKey, TimeSpan.FromSeconds(15));
        if (IfeoRedirect.RestoreSubKey(subKey, saved, SelfExePath))
        {
            PendingKey.Complete(subKey);
            AppLog.Info("  -> IFEO restored");
        }
    }

    private sealed record TrackedTarget(string Display, int? Pid, string? ProcessName, HashSet<int> PreExistingPids);

    private static List<TrackedTarget> StartAll(List<TargetEntry> list, string when, int defaultDelaySec = 0)
    {
        var tracked = new List<TrackedTarget>();
        for (int i = 0; i < list.Count; i++)
        {
            TargetEntry t = list[i];
            int delay = t.DelaySeconds > 0 ? t.DelaySeconds : (i == 0 ? defaultDelaySec : 0);
            if (delay > 0)
            {
                AppLog.Info($"  -> [{when}] waiting {delay}s before {t.Display}");
                Thread.Sleep(delay * 1000);
            }
            AppLog.Info($"  -> [{when}] {t.Display}");

            string? procName = PathLocator.ResolveTargetProcessName(t.Path);
            HashSet<int> prePids = t.CloseOnGameExit && !string.IsNullOrWhiteSpace(procName)
                ? SnapshotPids(procName)
                : [];

            int? pid = StartOne(t);
            if (t.CloseOnGameExit && (pid is not null || !string.IsNullOrWhiteSpace(procName)))
                tracked.Add(new TrackedTarget(t.Display, pid, procName, prePids));

            if (list.Count > 1 && i + 1 < list.Count)
                Thread.Sleep(1000);
        }
        return tracked;
    }

    private static int? StartOne(TargetEntry t)
    {
        try
        {
            if (LaunchTarget.IsUri(t.Path))
            {
                using Process? p = Process.Start(new ProcessStartInfo(t.Path) { UseShellExecute = true });
                AppLog.Info($"  -> ShellExecute {t.Path}");
                return p?.Id;
            }

            string? workDir = null;
            try { workDir = Path.GetDirectoryName(t.Path); } catch { }

            ProcessWindowStyle winStyle = t.WindowStyle switch
            {
                TargetWindowStyle.Minimized => ProcessWindowStyle.Minimized,
                TargetWindowStyle.Hidden => ProcessWindowStyle.Hidden,
                _ => ProcessWindowStyle.Normal
            };

            if (LaunchTarget.IsScript(t.Path))
            {
                var ss = new ProcessStartInfo(t.Path)
                {
                    UseShellExecute = true,
                    WindowStyle = winStyle,
                    WorkingDirectory = workDir ?? ""
                };
                if (!string.IsNullOrWhiteSpace(t.Args)) ss.Arguments = t.Args;
                using Process? p = Process.Start(ss);
                AppLog.Info($"  -> started (script, {t.WindowStyle}) {t.Path}");
                return p?.Id;
            }

            var si = new ProcessStartInfo(t.Path)
            {
                WorkingDirectory = workDir ?? "",
                WindowStyle = winStyle
            };
            if (!string.IsNullOrWhiteSpace(t.Args)) si.Arguments = t.Args;

            if (ExeKind.IsConsole(t.Path) || t.WindowStyle == TargetWindowStyle.Hidden)
            {
                si.UseShellExecute = false;
                si.CreateNoWindow = true;
                using Process? p = Process.Start(si);
                AppLog.Info($"  -> started (hidden/no-console) {t.Path}");
                return p?.Id;
            }
            else
            {
                si.UseShellExecute = true;
                using Process? p = Process.Start(si);
                AppLog.Info($"  -> started ({t.WindowStyle}) {t.Path}");
                return p?.Id;
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn($"  -> start failed ({t.Path}): {AppLog.Describe(ex)}");
            return null;
        }
    }

    private static void CloseTrackedTargets(List<TrackedTarget> targets)
    {
        foreach (TrackedTarget t in targets)
        {
            bool closedDirect = false;
            if (t.Pid is int pid)
                closedDirect = TryCloseProcessById(pid, t.Display);

            if (!closedDirect && !string.IsNullOrWhiteSpace(t.ProcessName))
            {
                try
                {
                    Process[] procs = Process.GetProcessesByName(t.ProcessName);
                    foreach (Process p in procs)
                    {
                        try
                        {
                            if (!t.PreExistingPids.Contains(p.Id))
                                TryCloseProcess(p, t.Display);
                        }
                        finally { p.Dispose(); }
                    }
                }
                catch (Exception ex)
                {
                    AppLog.Warn($"  -> close-on-exit scan failed ({t.Display}): {AppLog.Describe(ex)}");
                }
            }
        }
    }

    private static bool TryCloseProcessById(int pid, string display)
    {
        try
        {
            using Process p = Process.GetProcessById(pid);
            if (p.HasExited) return false;
            TryCloseProcess(p, display);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void TryCloseProcess(Process p, string display)
    {
        try
        {
            if (p.HasExited) return;
            AppLog.Info($"  -> [close-on-exit] closing {display} (pid={p.Id})");
            try { p.CloseMainWindow(); } catch { }
            if (!p.WaitForExit(3000) && !p.HasExited)
            {
                p.Kill(entireProcessTree: true);
                AppLog.Info($"  -> [close-on-exit] killed {display} (pid={p.Id})");
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn($"  -> [close-on-exit] failed ({display}): {AppLog.Describe(ex)}");
        }
    }

    private static void WaitForProcessExit(int pid)
    {
        try
        {
            using Process p = Process.GetProcessById(pid);
            p.WaitForExit();
        }
        catch { }
    }

    private static HashSet<int> SnapshotPids(string procName)
    {
        var set = new HashSet<int> { Environment.ProcessId };
        if (string.IsNullOrWhiteSpace(procName)) return set;
        try
        {
            Process[] procs = Process.GetProcessesByName(procName);
            foreach (Process p in procs)
            {
                try { set.Add(p.Id); } catch { }
                finally { p.Dispose(); }
            }
        }
        catch { }
        return set;
    }

    private static int? WaitForNewGame(string procName, int seconds, HashSet<int> excludePids)
    {
        if (string.IsNullOrWhiteSpace(procName)) return null;
        int rounds = Math.Max(1, seconds / 2);
        for (int i = 0; i < rounds; i++)
        {
            try
            {
                Process[] procs = Process.GetProcessesByName(procName);
                int? hit = null;
                foreach (Process p in procs)
                {
                    try
                    {
                        if (hit is null && !excludePids.Contains(p.Id))
                            hit = p.Id;
                    }
                    catch { }
                    finally { p.Dispose(); }
                }
                if (hit is not null) return hit;
            }
            catch { }
            Thread.Sleep(2000);
        }
        return null;
    }

    private static int GetParentPid()
    {
        try
        {
            var pbi = new ProcessBasicInformation();
            using Process me = Process.GetCurrentProcess();
            int status = NtQueryInformationProcess(me.Handle, 0, ref pbi, Marshal.SizeOf<ProcessBasicInformation>(), out _);
            return status == 0 ? pbi.InheritedFromUniqueProcessId.ToInt32() : -1;
        }
        catch { return -1; }
    }

    private static string GetProcessName(int pid)
    {
        if (pid <= 0) return "?";
        try
        {
            using Process p = Process.GetProcessById(pid);
            return p.ProcessName;
        }
        catch { return "?"; }
    }

    private static bool IsElevated()
    {
        try
        {
            using WindowsIdentity id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    }

    private static void TryYieldForForeignLaunch(string parentName, bool elevated)
    {
        if (elevated)
        {
            List<string> removed = IfeoRedirect.DisableAllPointingTo(SelfExePath);
            if (removed.Count > 0)
            {
                YieldState state = YieldStateStore.CreateSelfYieldState(parentName, removed, TimeSpan.FromMinutes(10));
                YieldStateStore.Save(state, BaseDir);
                AppLog.Info($"  -> foreign-launch detected from parent={parentName}, self-yielded {removed.Count} IFEO keys for 10m (event={state.EventId})");
                SpawnYieldRestoreWaiter(state.EventId);
                return;
            }

            AppLog.Info($"  -> foreign-launch detected from parent={parentName}, no active IFEO keys to self-yield");
            return;
        }

        AppLog.Info($"  -> foreign-launch detected from parent={parentName} (non-elevated), signaling GUI yield");
        YieldStateStore.SignalForeignLaunch(parentName, BaseDir);
    }

    private static void SpawnYieldRestoreWaiter(string eventId)
    {
        try
        {
            var psi = new ProcessStartInfo(SelfExePath)
            {
                Arguments = $"--yield-restore {eventId}",
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = BaseDir
            };
            using Process? p = Process.Start(psi);
            AppLog.Info($"  -> spawned yield-restore waiter pid={p?.Id} event={eventId}");
        }
        catch (Exception ex)
        {
            AppLog.Warn($"  -> failed to spawn yield-restore waiter: {AppLog.Describe(ex)}");
        }
    }

    private static void RunYieldRestoreWaiter(string eventId)
    {
        using IDisposable? scope = HandoffTracker.EnterYieldRestoreScope();
        AppLog.Info($"[yield-restore] started pid={Environment.ProcessId} event={eventId}");
        long maxWaitTicks = TimeSpan.FromMinutes(30).Ticks;

        while (true)
        {
            YieldState? state = YieldStateStore.Load(BaseDir);
            if (state is null ||
                !string.Equals(state.EventId, eventId, StringComparison.Ordinal) ||
                state.UntilUtcTicks <= 0 ||
                state.YieldedKeys.Count == 0)
            {
                AppLog.Info($"[yield-restore] state cleared or superseded, exiting (event={eventId})");
                return;
            }

            long remainingTicks = state.UntilUtcTicks - DateTime.UtcNow.Ticks;
            if (remainingTicks <= 0)
            {
                string quotedStub = "\"" + Path.GetFullPath(SelfExePath) + "\"";
                int restored = 0;
                foreach (string sub in state.YieldedKeys)
                {
                    using CrossProcessIfeoLock? mtx = CrossProcessIfeoLock.Acquire(sub, TimeSpan.FromSeconds(10));
                    if (string.IsNullOrEmpty(IfeoRedirect.ReadSubKey(sub)) &&
                        IfeoRedirect.RestoreSubKey(sub, quotedStub, SelfExePath))
                    {
                        restored++;
                    }
                }
                YieldStateStore.Clear(BaseDir);
                AppLog.Info($"[yield-restore] 让路到期，已自动恢复 {restored}/{state.YieldedKeys.Count} 个重定向键 (event={eventId})");
                return;
            }

            if (remainingTicks > maxWaitTicks)
            {
                AppLog.Warn($"[yield-restore] remaining duration exceeds safety cap, exiting (event={eventId})");
                return;
            }

            int sleepMs = (int)Math.Clamp(remainingTicks / TimeSpan.TicksPerMillisecond, 250, 3000);
            Thread.Sleep(sleepMs);
        }
    }

    private static bool IsLauncherName(string? n)
    {
        if (string.IsNullOrWhiteSpace(n)) return false;
        return n.Equals("hyp", StringComparison.OrdinalIgnoreCase)
            || n.Equals("hyphelper", StringComparison.OrdinalIgnoreCase)
            || n.Equals("launcher", StringComparison.OrdinalIgnoreCase)
            || n.Equals("hoyoplay", StringComparison.OrdinalIgnoreCase);
    }
}
