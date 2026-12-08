using System.Diagnostics;
using System.Text;
using HOYORedirectX.Core;
using HOYORedirectX.Core.Apps;
using HOYORedirectX.Core.Config;
using HOYORedirectX.Core.Detection;
using HOYORedirectX.Core.Games;
using HOYORedirectX.Core.Logging;
using HOYORedirectX.Core.Redirect;
using HOYORedirectX.Core.Runtime;
using HOYORedirectX.Core.Update;
using Xunit;

namespace HOYORedirectX.Core.Tests;

public sealed class CoreTests : IDisposable
{
    private readonly string _tempDir;

    public CoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "HOYORedirectXTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        PendingKey.SetDirectoryForTests(null);
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Theory]
    [InlineData(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\YuanShen.exe", true)]
    [InlineData(@"HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\StarRail.exe", true)]
    [InlineData(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run\Evil.exe", false)]
    [InlineData(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\..\Run\Evil.exe", false)]
    [InlineData(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\Sub\YuanShen.exe", false)]
    [InlineData(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\NotAnExe", false)]
    public void IfeoSubKeyValidation_EnforcesStrictDirectChild(string input, bool expected)
    {
        bool ok = IfeoRedirect.IsValidDirectIfeoSubKey(input, out _);
        Assert.Equal(expected, ok);
    }

    [Fact]
    public void ExtractExecutableToken_HandlesQuotedAndArgs()
    {
        Assert.Equal(@"C:\Program Files\HOYORedirectX\stubw.exe",
            IfeoRedirect.ExtractExecutableToken("\"C:\\Program Files\\HOYORedirectX\\stubw.exe\" --flag"));
        Assert.Equal(@"C:\Tools\dbg.exe",
            IfeoRedirect.ExtractExecutableToken(@"C:\Tools\dbg.exe -p 123"));
        Assert.True(IfeoRedirect.SamePath("\"C:\\Program Files\\HOYORedirectX\\stubw.exe\"",
            @"c:\program files\hoyoredirectx\stubw.exe"));
    }

    [Theory]
    [InlineData("simple", "simple")]
    [InlineData("", "\"\"")]
    [InlineData("hello world", "\"hello world\"")]
    [InlineData(@"C:\My Game\", "\"C:\\My Game\\\\\"")]
    [InlineData("a\"b", "\"a\\\"b\"")]
    [InlineData(@"a\""b", "\"a\\\\\\\"b\"")]
    public void CommandLineQuoter_FollowsWindowsRules(string input, string expected)
    {
        Assert.Equal(expected, CommandLineQuoter.Quote(input));
    }

    [Fact]
    public void AppLog_RedactsSensitiveTokens()
    {
        string raw = "args=YuanShen.exe || login_auth_ticket=SECRET12345 || -monitor 1 || access_token=ABC_XYZ";
        string redacted = AppLog.Redact(raw);
        Assert.DoesNotContain("SECRET12345", redacted);
        Assert.DoesNotContain("ABC_XYZ", redacted);
        Assert.Contains("login_auth_ticket=[REDACTED]", redacted);
        Assert.Contains("access_token=[REDACTED]", redacted);
    }

    [Fact]
    public void PendingKey_RejectsForgedNotesAndSkipsLiveOwner()
    {
        string pendingDir = Path.Combine(_tempDir, "pending");
        Directory.CreateDirectory(pendingDir);
        PendingKey.SetDirectoryForTests(pendingDir);

        string expectedStub = @"C:\Program Files\HOYORedirectX\stubw.exe";
        string validSub = IfeoRedirect.SubKeyOf("YuanShen.exe")!;

        // 1. Live owner (current process) must NOT be recovered prematurely
        PendingKey.Write(validSub, $"\"{expectedStub}\"");
        var restored = new List<(string Sub, string Val)>();
        int countLive = PendingKey.RecoverAll(expectedStub, _ => null, (s, v) => { restored.Add((s, v)); return true; });
        Assert.Equal(0, countLive);
        Assert.Empty(restored);
        PendingKey.Complete(validSub);

        // 2. Forged note pointing to evil.exe with dead PID must be rejected & deleted
        string forgedFile = Path.Combine(pendingDir, "pending-forged.json");
        File.WriteAllText(forgedFile, """
            {"SubKey":"SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion\\Image File Execution Options\\notepad.exe","Value":"C:\\evil.exe","OwnerPid":999999,"OwnerStartUtcTicks":1}
            """, Encoding.UTF8);

        // 3. Genuine orphaned note with dead PID matching expectedStub must be recovered
        string orphanFile = Path.Combine(pendingDir, "pending-orphan.json");
        File.WriteAllText(orphanFile, $$"""
            {"SubKey":"{{validSub.Replace("\\", "\\\\")}}","Value":"\"{{expectedStub.Replace("\\", "\\\\")}}\"","OwnerPid":999999,"OwnerStartUtcTicks":1}
            """, Encoding.UTF8);

        int count = PendingKey.RecoverAll(expectedStub, _ => null, (s, v) => { restored.Add((s, v)); return true; });
        Assert.Equal(1, count);
        Assert.Single(restored);
        Assert.Equal(validSub, restored[0].Sub);
        Assert.False(File.Exists(forgedFile));
        Assert.False(File.Exists(orphanFile));
    }

    [Fact]
    public void ConfigService_MigratesLegacyIniAndPreservesExplicitEmptyTargets()
    {
        string ini = Path.Combine(_tempDir, AppInfo.LegacyConfigIniFile);
        File.WriteAllLines(ini,
        [
            "launcherDir=D:\\miHoYo Launcher",
            "redirectOn=1",
            "theme=dark",
            "lastUpdateCheck=638900000000000000",
            "afterTimeout=180",
            "selected=hkrpg_cn",
            "hk4e_cn_exe=D:\\Games\\YuanShen.exe",
            "hk4e_cn_launch=target",
            "hk4e_cn_target_0_path=hutao://launch/",
            "hk4e_cn_target_0_enabled=1",
            "hk4e_cn_target_1_path=D:\\Tools\\BetterGI.exe",
            "hk4e_cn_target_1_after=1",
            "hk4e_cn_target_1_args=--auto"
        ], Encoding.UTF8);

        var svc = new ConfigService(_tempDir);
        svc.Load();

        Assert.Equal(@"D:\miHoYo Launcher", svc.Data.LauncherDir);
        Assert.True(svc.Data.RedirectIntentOn);
        Assert.Equal("dark", svc.Data.ThemeMode);
        Assert.Equal(638900000000000000L, svc.Data.LastUpdateCheckUtcTicks);
        Assert.Equal(180, svc.Data.AfterTimeoutSec);
        Assert.Equal(GameCatalog.StarRailId, svc.Data.SelectedGameId);

        GameConfigData genshin = svc.Data.GetOrCreateGame(GameCatalog.GenshinId);
        Assert.Equal(@"D:\Games\YuanShen.exe", genshin.ExePath);
        Assert.Equal(LaunchMode.ByTarget, genshin.LaunchMode);
        Assert.Equal(2, genshin.Targets.Count);
        Assert.True(genshin.Targets[1].AfterGame);
        Assert.Equal("--auto", genshin.Targets[1].Args);

        // Clearing Genshin targets must stay empty after reload
        LaunchProfilePreset activeGenshin = genshin.EnsureActiveProfile();
        activeGenshin.Targets.Clear();
        activeGenshin.TargetsCustomized = true;
        genshin.EnsureActiveProfile();
        svc.Save();

        var svc2 = new ConfigService(_tempDir);
        svc2.Load();
        Assert.Empty(svc2.Data.GetOrCreateGame(GameCatalog.GenshinId).Targets);
    }

    [Fact]
    public void UpdateChecker_VerifiesExactAssetNameAndComparesSemVer()
    {
        string sampleFile = Path.Combine(_tempDir, "HOYORedirectX-Setup-2.1.0.exe");
        File.WriteAllText(sampleFile, "installer-binary-content", Encoding.UTF8);
        string hash = UpdateChecker.HashFile(sampleFile)!;

        string sums = $"{hash}  {AppInfo.SetupExe}\n0000000000000000000000000000000000000000000000000000000000000000  Uninstall.exe\n";
        Assert.True(UpdateChecker.Verify(sampleFile, AppInfo.SetupExe, sums));
        Assert.False(UpdateChecker.Verify(sampleFile, "WrongName.exe", sums));

        Assert.True(UpdateChecker.CompareVersion("2.0.1", "2.0.0") > 0);
        Assert.True(UpdateChecker.CompareVersion("2.0.0-beta", "2.0.0") < 0);
        Assert.Equal(0, UpdateChecker.CompareVersion("v2.0.0", "2.0.0"));

        Assert.True(UpdateChecker.IsAllowedDownloadUrl("https://github.com/MingShengZouZu/HOYORedirectX/releases/download/v2.0.0/HOYORedirectX-Setup.exe"));
        Assert.False(UpdateChecker.IsAllowedDownloadUrl("http://github.com/evil.exe"));
        Assert.False(UpdateChecker.IsAllowedDownloadUrl("https://evil.example.com/HOYORedirectX-Setup.exe"));
    }

    [Fact]
    public void YieldStateStore_RoundTripWorks()
    {
        YieldStateStore.SignalForeignLaunch("Snap.Hutao", _tempDir);
        YieldState? loaded = YieldStateStore.Load(_tempDir);
        Assert.NotNull(loaded);
        Assert.Equal("Snap.Hutao", loaded!.ForeignParent);
        Assert.False(string.IsNullOrEmpty(loaded.EventId));

        YieldStateStore.Clear(_tempDir);
        Assert.Null(YieldStateStore.Load(_tempDir));
    }

    [Fact]
    public void ConfigService_SupportsMultiProfilesCustomGamesAndOnGameExit()
    {
        var svc = new ConfigService(_tempDir);
        svc.Load();

        // Add custom game
        var custom = new CustomGameDefinition
        {
            Id = "custom_wuwa",
            DisplayName = "Wuthering Waves",
            ExeName = "Client-Win64-Shipping.exe",
            AccentHex = "#2ED8A3"
        };
        svc.Data.CustomGames.Add(custom);
        GameConfigData gc = svc.Data.GetOrCreateGame(custom.Id);
        gc.ExePath = @"D:\Games\WutheringWaves\Client-Win64-Shipping.exe";

        // Add a second profile with OnGameExit + DelaySeconds
        var daily = new LaunchProfilePreset
        {
            Id = "daily",
            Name = "日常清体力",
            LaunchMode = LaunchMode.BySelf,
            TargetsCustomized = true,
            Targets =
            [
                new TargetEntry { Path = @"D:\Tools\Helper.exe", EffectiveTiming = TargetTiming.AfterGame, DelaySeconds = 5 },
                new TargetEntry { Path = @"D:\Tools\Cleanup.bat", EffectiveTiming = TargetTiming.OnGameExit, DelaySeconds = 2 }
            ]
        };
        gc.Profiles.Add(daily);
        gc.ActiveProfileId = daily.Id;
        gc.EnsureActiveProfile();
        svc.Save();

        // Reload and verify
        var svc2 = new ConfigService(_tempDir);
        svc2.Load();
        GameProfile? found = GameCatalog.FindByExe(@"D:\Games\WutheringWaves\Client-Win64-Shipping.exe", svc2.Data.CustomGames);
        Assert.NotNull(found);
        Assert.Equal("custom_wuwa", found!.Id);

        GameConfigData reloaded = svc2.Data.GetOrCreateGame("custom_wuwa");
        LaunchProfilePreset active = reloaded.EnsureActiveProfile();
        Assert.Equal("daily", active.Id);
        Assert.Equal(2, active.Targets.Count);
        Assert.Equal(TargetTiming.AfterGame, active.Targets[0].EffectiveTiming);
        Assert.Equal(5, active.Targets[0].DelaySeconds);
        Assert.Equal(TargetTiming.OnGameExit, active.Targets[1].EffectiveTiming);
        Assert.Equal(2, active.Targets[1].DelaySeconds);
    }

    [Fact]
    public void LaunchHistoryStore_AppendsAndCapsAt50()
    {
        for (int i = 0; i < 55; i++)
        {
            LaunchHistoryStore.Append(new LaunchHistoryRecord
            {
                TimestampUtcTicks = DateTime.UtcNow.Ticks + i,
                GameId = GameCatalog.GenshinId,
                GameName = "原神",
                ProfileName = "默认预设",
                Route = "launcher",
                ParentProcess = "HYP",
                Succeeded = true,
                DurationMs = 1200 + i,
                Summary = $"run #{i}"
            }, _tempDir);
        }

        List<LaunchHistoryRecord> list = LaunchHistoryStore.Load(_tempDir);
        Assert.Equal(50, list.Count);
        Assert.Equal("run #54", list[0].Summary);

        LaunchHistoryStore.Clear(_tempDir);
        Assert.Empty(LaunchHistoryStore.Load(_tempDir));
    }

    [Fact]
    public void KnownToolsDetector_StrictlyFiltersByGameId()
    {
        List<DiscoveredTool> hsr = KnownToolsDetector.Discover(GameCatalog.StarRailId);
        Assert.All(hsr, t => Assert.Equal(GameCatalog.StarRailId, t.GameId));
        Assert.DoesNotContain(hsr, t => t.Path.Contains("hutao", StringComparison.OrdinalIgnoreCase) || t.Path.Contains("BetterGI", StringComparison.OrdinalIgnoreCase));

        List<DiscoveredTool> zzz = KnownToolsDetector.Discover(GameCatalog.ZenlessId);
        Assert.All(zzz, t => Assert.Equal(GameCatalog.ZenlessId, t.GameId));
        Assert.DoesNotContain(zzz, t => t.Path.Contains("hutao", StringComparison.OrdinalIgnoreCase) || t.Path.Contains("BetterGI", StringComparison.OrdinalIgnoreCase));

        List<DiscoveredTool> custom = KnownToolsDetector.Discover("custom_unknown_game");
        Assert.Empty(custom);
    }

    [Fact]
    public void TargetEntry_CloseOnGameExit_PersistsAndClones()
    {
        var svc = new ConfigService(_tempDir);
        GameConfigData gc = svc.Data.GetOrCreateGame(GameCatalog.StarRailId);
        LaunchProfilePreset preset = gc.EnsureActiveProfile();
        preset.Targets.Clear();
        preset.Targets.Add(new TargetEntry
        {
            Path = @"D:\Tools\Companion.exe",
            EffectiveTiming = TargetTiming.AfterGame,
            DelaySeconds = 3,
            Enabled = true,
            CloseOnGameExit = true
        });
        preset.TargetsCustomized = true;
        svc.Save();

        TargetEntry cloned = preset.Targets[0].Clone();
        Assert.True(cloned.CloseOnGameExit);

        var reloaded = new ConfigService(_tempDir);
        reloaded.Load();
        LaunchProfilePreset p2 = reloaded.Data.GetOrCreateGame(GameCatalog.StarRailId).EnsureActiveProfile();
        Assert.Single(p2.Targets);
        Assert.True(p2.Targets[0].CloseOnGameExit);
        Assert.Equal(TargetTiming.AfterGame, p2.Targets[0].EffectiveTiming);
    }

    [Fact]
    public void TargetWindowStyle_And_SuspendedGameIds_Persist()
    {
        var svc = new ConfigService(_tempDir);
        svc.Data.SuspendedGameIds = [GameCatalog.GenshinId, GameCatalog.StarRailId];
        GameConfigData gc = svc.Data.GetOrCreateGame(GameCatalog.ZenlessId);
        LaunchProfilePreset preset = gc.EnsureActiveProfile();
        preset.Targets.Clear();
        preset.Targets.Add(new TargetEntry
        {
            Path = @"D:\Tools\SilentHelper.exe",
            EffectiveTiming = TargetTiming.BeforeGame,
            WindowStyle = TargetWindowStyle.Minimized,
            Enabled = true
        });
        preset.TargetsCustomized = true;
        svc.Save();

        TargetEntry cloned = preset.Targets[0].Clone();
        Assert.Equal(TargetWindowStyle.Minimized, cloned.WindowStyle);

        var reloaded = new ConfigService(_tempDir);
        reloaded.Load();
        Assert.Equal(2, reloaded.Data.SuspendedGameIds.Count);
        LaunchProfilePreset p2 = reloaded.Data.GetOrCreateGame(GameCatalog.ZenlessId).EnsureActiveProfile();
        Assert.Equal(TargetWindowStyle.Minimized, p2.Targets[0].WindowStyle);
    }

    [Fact]
    public void KnownToolsDetector_RespectsCustomToolRulesPerGame()
    {
        string toolDir = Path.Combine(_tempDir, "MyCustomHelper");
        Directory.CreateDirectory(toolDir);
        string fakeExe = Path.Combine(toolDir, "MyTool.exe");
        File.WriteAllText(fakeExe, "stub");

        var rules = new List<CustomToolRule>
        {
            new()
            {
                GameId = GameCatalog.ZenlessId,
                Name = "Custom ZZZ Tool",
                Folders = [toolDir],
                Pattern = "MyTool.exe",
                Timing = TargetTiming.AfterGame,
                DelaySeconds = 4
            }
        };

        List<DiscoveredTool> zzzFound = KnownToolsDetector.Discover(GameCatalog.ZenlessId, rules);
        Assert.Contains(zzzFound, t => string.Equals(t.Path, fakeExe, StringComparison.OrdinalIgnoreCase));

        List<DiscoveredTool> hsrFound = KnownToolsDetector.Discover(GameCatalog.StarRailId, rules);
        Assert.DoesNotContain(hsrFound, t => string.Equals(t.Path, fakeExe, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void TargetWindowStyle_Stealth_PersistsAndResolvesProcessName()
    {
        var svc = new ConfigService(_tempDir);
        GameConfigData gc = svc.Data.GetOrCreateGame(GameCatalog.GenshinId);
        LaunchProfilePreset preset = gc.EnsureActiveProfile();
        preset.Targets.Clear();
        preset.Targets.Add(new TargetEntry
        {
            Path = "hutao://launch/",
            EffectiveTiming = TargetTiming.BeforeGame,
            WindowStyle = TargetWindowStyle.Stealth,
            Enabled = true
        });
        preset.TargetsCustomized = true;
        svc.Save();

        var reloaded = new ConfigService(_tempDir);
        reloaded.Load();
        LaunchProfilePreset p2 = reloaded.Data.GetOrCreateGame(GameCatalog.GenshinId).EnsureActiveProfile();
        Assert.Equal(TargetWindowStyle.Stealth, p2.Targets[0].WindowStyle);

        Assert.Equal("MyLauncher", PathLocator.ResolveTargetProcessName(@"C:\Tools\MyLauncher.exe"));
        Assert.Null(PathLocator.ResolveTargetProcessName("nonexistent-scheme-xyz://launch/"));
        Assert.Null(PathLocator.ResolveTargetProcessName(""));
    }

    [Fact]
    public void LaunchTarget_RecommendWindowStyle_DetectsUriScriptsConsoleAndGui()
    {
        Assert.Equal(TargetWindowStyle.Stealth, LaunchTarget.RecommendWindowStyle("hutao://launch/").Style);
        Assert.Equal(TargetWindowStyle.Hidden, LaunchTarget.RecommendWindowStyle(@"C:\Scripts\prep.bat").Style);
        Assert.Equal(TargetWindowStyle.Hidden, LaunchTarget.RecommendWindowStyle(@"C:\Scripts\prep.ps1").Style);
        Assert.Equal(TargetWindowStyle.Stealth, LaunchTarget.RecommendWindowStyle(@"C:\Apps\Snap.Hutao.Remastered.exe").Style);
        Assert.Equal(TargetWindowStyle.Normal, LaunchTarget.RecommendWindowStyle(@"C:\Tools\BetterGI.exe").Style);

        string cmdPath = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        if (File.Exists(cmdPath))
        {
            Assert.True(LaunchTarget.IsConsoleExecutable(cmdPath));
            Assert.Equal(TargetWindowStyle.Hidden, LaunchTarget.RecommendWindowStyle(cmdPath).Style);
        }

        string notepadPath = Path.Combine(Environment.SystemDirectory, "notepad.exe");
        if (File.Exists(notepadPath))
        {
            Assert.False(LaunchTarget.IsConsoleExecutable(notepadPath));
            Assert.Equal(TargetWindowStyle.Normal, LaunchTarget.RecommendWindowStyle(notepadPath).Style);
        }

        foreach (TargetWindowStyle style in Enum.GetValues<TargetWindowStyle>())
            Assert.False(string.IsNullOrWhiteSpace(LaunchTarget.DescribeWindowStyle(style)));

        // Fresh Genshin default profile should auto-assign Stealth for hutao://launch/
        var freshCfg = new GameConfigData();
        LaunchProfilePreset def = freshCfg.EnsureActiveProfile(GameCatalog.Default.DefaultTarget);
        Assert.Single(def.Targets);
        Assert.Equal(TargetWindowStyle.Stealth, def.Targets[0].WindowStyle);
    }

    [Fact]
    public void YieldStateStore_SelfAndProactiveStates_RoundTripAndForeignPolicy()
    {
        Assert.True(YieldStateStore.ShouldTriggerForeignYield(shortcutMode: false, parentIsLauncher: false));
        Assert.False(YieldStateStore.ShouldTriggerForeignYield(shortcutMode: false, parentIsLauncher: true));
        Assert.False(YieldStateStore.ShouldTriggerForeignYield(shortcutMode: true, parentIsLauncher: false));

        YieldState selfYield = YieldStateStore.CreateSelfYieldState(
            "Snap.Hutao.Remastered",
            [IfeoRedirect.IfeoBase + @"\YuanShen.exe"],
            TimeSpan.FromMinutes(10));
        YieldStateStore.Save(selfYield, _tempDir);

        YieldState? loadedSelf = YieldStateStore.Load(_tempDir);
        Assert.NotNull(loadedSelf);
        Assert.False(loadedSelf!.IsProactive);
        Assert.Equal("Snap.Hutao.Remastered", loadedSelf.ForeignParent);
        Assert.Single(loadedSelf.YieldedKeys);
        Assert.True(loadedSelf.UntilUtcTicks > loadedSelf.DetectedUtcTicks);

        YieldState proactive = YieldStateStore.CreateProactiveYieldState(
            "Starward",
            [IfeoRedirect.IfeoBase + @"\StarRail.exe"]);
        YieldStateStore.Save(proactive, _tempDir);

        YieldState? loadedProactive = YieldStateStore.Load(_tempDir);
        Assert.NotNull(loadedProactive);
        Assert.True(loadedProactive!.IsProactive);
        Assert.Equal("Starward", loadedProactive.ProactiveProcessName);
        Assert.Equal(0, loadedProactive.UntilUtcTicks);
        Assert.Single(loadedProactive.YieldedKeys);

        YieldStateStore.Clear(_tempDir);
        Assert.Null(YieldStateStore.Load(_tempDir));
    }

    [Fact]
    public void HandoffTracker_YieldRestoreScope_DoesNotTriggerHandoff()
    {
        using (HandoffTracker.EnterYieldRestoreScope())
        {
            Assert.False(HandoffTracker.IsHandoffInProgress());
            using (HandoffTracker.EnterHandoffScope())
            {
                Assert.True(HandoffTracker.IsHandoffInProgress());
            }
            Assert.False(HandoffTracker.IsHandoffInProgress());
        }
    }

    [Fact]
    public void PathLocator_CollectWatchedLauncherProcesses_FiltersCorrectly()
    {
        var cfg = new AppConfigData();
        GameConfigData genshin = cfg.GetOrCreateGame(GameCatalog.GenshinId);
        genshin.ExePath = @"D:\Games\Genshin\YuanShen.exe";
        LaunchProfilePreset preset = genshin.EnsureActiveProfile();
        preset.Targets.Clear();
        preset.Targets.Add(new TargetEntry { Path = @"D:\Tools\CustomInjector.exe", Enabled = true, Timing = TargetTiming.BeforeGame });
        preset.Targets.Add(new TargetEntry { Path = @"D:\Tools\DisabledLauncher.exe", Enabled = false, Timing = TargetTiming.BeforeGame });
        preset.Targets.Add(new TargetEntry { Path = @"D:\Tools\AfterHelper.exe", Enabled = true, Timing = TargetTiming.AfterGame });
        preset.Targets.Add(new TargetEntry { Path = @"D:\Official\HYP.exe", Enabled = true, Timing = TargetTiming.BeforeGame });
        preset.Targets.Add(new TargetEntry { Path = @"D:\Games\Genshin\YuanShen.exe", Enabled = true, Timing = TargetTiming.BeforeGame });

        List<string> watched = PathLocator.CollectWatchedLauncherProcesses(cfg);
        Assert.Contains("Snap.Hutao.Remastered", watched, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("Starward", watched, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("CustomInjector", watched, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("DisabledLauncher", watched, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("AfterHelper", watched, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("HYP", watched, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("YuanShen", watched, StringComparer.OrdinalIgnoreCase);
    }
}
