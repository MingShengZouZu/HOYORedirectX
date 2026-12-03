using System.IO;
using HOYORedirectX.Core.Logging;
using HOYORedirectX.Core.Redirect;
using HOYORedirectX.Core.Runtime;

namespace HOYORedirectX.App.Services;

public sealed record YieldTickResult(bool IsYielding, string RemainingText, string? NewlyYieldedParent, int YieldedCount);

/// <summary>
/// Manages structured yield-state.json polling, EventId deduplication, countdown, and IFEO key restoration.
/// </summary>
public sealed class YieldMonitorService(string baseDir, string stubPath)
{
    private string _lastHandledEventId = "";

    public bool Initialize()
    {
        YieldState? existing = YieldStateStore.Load(baseDir);
        if (existing is not null && !string.IsNullOrEmpty(existing.EventId))
        {
            _lastHandledEventId = existing.EventId;
            return existing.UntilUtcTicks > DateTime.UtcNow.Ticks;
        }
        return false;
    }

    public YieldTickResult Poll()
    {
        YieldState? state = YieldStateStore.Load(baseDir);
        if (state is null)
            return new(false, "", null, 0);

        long nowTicks = DateTime.UtcNow.Ticks;

        if (!string.IsNullOrEmpty(state.EventId) && state.EventId != _lastHandledEventId && state.UntilUtcTicks == 0)
        {
            _lastHandledEventId = state.EventId;
            List<string> removed = IfeoRedirect.DisableAllPointingTo(stubPath);
            if (removed.Count > 0)
            {
                state.YieldedKeys = removed;
                state.UntilUtcTicks = DateTime.UtcNow.AddMinutes(10).Ticks;
                YieldStateStore.Save(state, baseDir);
                AppLog.Info($"检测到第三方直启 ({state.ForeignParent})，已让路 10 分钟（暂撤 {removed.Count} 键）");
                return new(true, "10:00", state.ForeignParent, removed.Count);
            }

            YieldStateStore.Clear(baseDir);
            return new(false, "", null, 0);
        }

        if (state.UntilUtcTicks > 0)
        {
            if (nowTicks >= state.UntilUtcTicks)
            {
                RestoreYieldedKeys();
                return new(false, "", null, 0);
            }

            TimeSpan left = TimeSpan.FromTicks(state.UntilUtcTicks - nowTicks);
            return new(true, $"{(int)left.TotalMinutes:D2}:{left.Seconds:D2}", null, state.YieldedKeys.Count);
        }

        return new(false, "", null, 0);
    }

    public void RestoreYieldedKeys()
    {
        YieldState? state = YieldStateStore.Load(baseDir);
        if (state is not null && state.YieldedKeys.Count > 0)
        {
            string quotedStub = "\"" + Path.GetFullPath(stubPath) + "\"";
            foreach (string sub in state.YieldedKeys)
            {
                if (string.IsNullOrEmpty(IfeoRedirect.ReadSubKey(sub)))
                    IfeoRedirect.RestoreSubKey(sub, quotedStub, stubPath);
            }
            AppLog.Info($"让路结束，已恢复 {state.YieldedKeys.Count} 个重定向键");
        }
        YieldStateStore.Clear(baseDir);
    }
}
