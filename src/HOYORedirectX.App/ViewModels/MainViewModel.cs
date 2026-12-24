using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HOYORedirectX.App.Services;
using HOYORedirectX.Core;
using HOYORedirectX.Core.Apps;
using HOYORedirectX.Core.Config;
using HOYORedirectX.Core.Detection;
using HOYORedirectX.Core.Games;
using HOYORedirectX.Core.Redirect;
using HOYORedirectX.Core.Runtime;
using HOYORedirectX.Core.Update;
using Wpf.Ui.Controls;

namespace HOYORedirectX.App.ViewModels;

public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly ConfigService _config;
    private readonly IDialogService _dialogs;
    private readonly TrayService _tray;
    private readonly YieldMonitorService _yieldMonitor;
    private readonly string _stubPath;
    private readonly PeriodicTimer _pollTimer = new(TimeSpan.FromMilliseconds(600));
    private readonly CancellationTokenSource _pollCts = new();
    private CancellationTokenSource? _infoDismissCts;
    private List<string> _watchedLaunchersCache = [];
    private long _watchedLaunchersCachedUtcTicks;
    private bool _disposed;
    private bool _suppressCallbacks;
    private bool _isMinimized;

    // Undo state for accidental target deletion
    private TargetEntry? _lastRemovedTarget;
    private int _lastRemovedTargetIndex = -1;
    private string? _lastRemovedTargetGameId;
    private string? _lastRemovedTargetProfileId;

    // Composed child ViewModels
    public HistoryViewModel History { get; }
    public DiagnosticsViewModel Diagnostics { get; }
    public SettingsViewModel Settings { get; }
    public OnboardingViewModel Onboarding { get; }

    public ObservableCollection<GameNavItemViewModel> Games { get; } = [];
    public ObservableCollection<LaunchProfilePreset> Profiles { get; } = [];
    public ObservableCollection<TargetItemViewModel> Targets { get; } = [];

    [ObservableProperty] private int _activeTabIndex; // 0=Workspace, 1=Diagnostics, 2=Settings, 3=History
    [ObservableProperty] private bool _isSidebarExpanded = true;
    [ObservableProperty] private GameNavItemViewModel? _selectedGame;
    [ObservableProperty] private LaunchProfilePreset? _selectedProfile;

    public double SidebarWidth => IsSidebarExpanded ? 236 : 78;
    public string SidebarToggleTooltip => LocalizationService.Get(IsSidebarExpanded ? "SidebarCollapse" : "SidebarExpand");
    public string VersionText => $"v{AppInfo.Version}";
    public bool MinimizeToTray => Settings.MinimizeToTray;
    public string CloseButtonAction => Settings.CloseButtonAction;

    public void SetCloseButtonAction(string action)
    {
        Settings.CloseButtonAction = action;
    }

    // Workspace state
    [ObservableProperty] private string _gameExePath = "";
    [ObservableProperty] private bool _isRedirectEnabled;
    [ObservableProperty] private bool _isOwnedByOther;
    [ObservableProperty] private bool _isHandoffActive;
    [ObservableProperty] private bool _isYielding;
    [ObservableProperty] private string _yieldRemainingText = "";
    [ObservableProperty] private bool _isGameRunning;
    [ObservableProperty] private string _statusPillText = "";
    [ObservableProperty] private string _statusPillColor = "#6E7B8B";
    [ObservableProperty] private string _statusPillTooltip = "";
    [ObservableProperty] private LaunchMode _selectedLaunchMode = LaunchMode.Auto;
    [ObservableProperty] private string _launchModeHint = "";
    [ObservableProperty] private bool _canRemoveSelectedGame;
    [ObservableProperty] private bool _canRemoveSelectedProfile;

    // InfoBar + Undo
    [ObservableProperty] private bool _isInfoOpen;
    [ObservableProperty] private string _infoTitle = "";
    [ObservableProperty] private string _infoMessage = "";
    [ObservableProperty] private InfoBarSeverity _infoSeverity = InfoBarSeverity.Informational;
    [ObservableProperty] private bool _canUndoRemoveTarget;

    // Global Pause / Resume All Redirects
    [ObservableProperty] private bool _hasAnyActiveRedirect;
    [ObservableProperty] private bool _hasSuspendedRedirects;
    public bool ShowPauseAllButton => HasAnyActiveRedirect || HasSuspendedRedirects;
    public string PauseAllButtonText => HasSuspendedRedirects && !HasAnyActiveRedirect ? "恢复全部接管" : "暂停全部接管";
    public SymbolRegular PauseAllIcon => HasSuspendedRedirects && !HasAnyActiveRedirect ? SymbolRegular.Play20 : SymbolRegular.Pause20;

    public bool IsWorkspaceTab => ActiveTabIndex == 0;
    public bool IsDiagnosticsTab => ActiveTabIndex == 1;
    public bool IsSettingsTab => ActiveTabIndex == 2;
    public bool IsHistoryTab => ActiveTabIndex == 3;

    public bool IsModeAuto { get => SelectedLaunchMode == LaunchMode.Auto; set { if (value) SetLaunchMode(LaunchMode.Auto); } }
    public bool IsModeSelf { get => SelectedLaunchMode == LaunchMode.BySelf; set { if (value) SetLaunchMode(LaunchMode.BySelf); } }
    public bool IsModeTarget { get => SelectedLaunchMode == LaunchMode.ByTarget; set { if (value) SetLaunchMode(LaunchMode.ByTarget); } }

    public MainViewModel(ConfigService config, IDialogService dialogs, TrayService tray)
    {
        _config = config;
        _dialogs = dialogs;
        _tray = tray;
        _stubPath = Path.Combine(_config.BaseDir, AppInfo.StubExe);
        _yieldMonitor = new YieldMonitorService(_config.BaseDir, _stubPath, GetWatchedLauncherProcesses);

        History = new HistoryViewModel(_config, _dialogs, ShowInfo);
        Diagnostics = new DiagnosticsViewModel(_config, () => SelectedGame?.Id, OnExternalConfigChanged, ShowInfo);
        Settings = new SettingsViewModel(_config, _dialogs, tray, OnExternalConfigChanged, ShowInfo);
        Onboarding = new OnboardingViewModel(_config, AutoDetect);

        LocalizationService.LanguageChanged += OnLanguageChanged;

        RebuildGameList();

        if (_config.IsFirstRun)
        {
            _config.AutoDetectAll(overwriteExisting: false);
            _config.Save();
            Onboarding.IsVisible = true;
        }

        IsYielding = _yieldMonitor.Initialize();
        LoadIntoView();
        CleanDanglingOnStartup();
        _ = RunPollLoopAsync();

        if (UpdateChecker.ShouldAutoCheck(_config.Data.LastUpdateCheckUtcTicks))
            _ = Settings.CheckUpdateCoreAsync(silentIfUpToDate: true);
    }

    public void SetWindowMinimized(bool minimized)
    {
        bool wasMinimized = _isMinimized;
        _isMinimized = minimized;
        if (wasMinimized && !minimized && !_disposed)
            RefreshAllStatuses();
    }

    private IReadOnlyCollection<string> GetWatchedLauncherProcesses()
    {
        long now = DateTime.UtcNow.Ticks;
        if (_watchedLaunchersCache.Count > 0 && now - _watchedLaunchersCachedUtcTicks < TimeSpan.FromSeconds(15).Ticks)
            return _watchedLaunchersCache;

        _watchedLaunchersCache = PathLocator.CollectWatchedLauncherProcesses(_config.Data);
        _watchedLaunchersCachedUtcTicks = now;
        return _watchedLaunchersCache;
    }

    private void OnLanguageChanged()
    {
        OnPropertyChanged(nameof(SidebarToggleTooltip));
        UpdateLaunchModeHint(SelectedLaunchMode);
        RefreshAllStatuses();
    }

    private void OnExternalConfigChanged()
    {
        RebuildGameList();
        LoadIntoView();
    }

    partial void OnIsSidebarExpandedChanged(bool value)
    {
        OnPropertyChanged(nameof(SidebarWidth));
        OnPropertyChanged(nameof(SidebarToggleTooltip));
    }

    partial void OnActiveTabIndexChanged(int value)
    {
        OnPropertyChanged(nameof(IsWorkspaceTab));
        OnPropertyChanged(nameof(IsDiagnosticsTab));
        OnPropertyChanged(nameof(IsSettingsTab));
        OnPropertyChanged(nameof(IsHistoryTab));
        if (value == 1) Diagnostics.Refresh();
        else if (value == 3) History.Refresh();
    }

    partial void OnHasAnyActiveRedirectChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowPauseAllButton));
        OnPropertyChanged(nameof(PauseAllButtonText));
        OnPropertyChanged(nameof(PauseAllIcon));
    }

    partial void OnHasSuspendedRedirectsChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowPauseAllButton));
        OnPropertyChanged(nameof(PauseAllButtonText));
        OnPropertyChanged(nameof(PauseAllIcon));
    }

    partial void OnSelectedProfileChanged(LaunchProfilePreset? value)
    {
        if (_suppressCallbacks || SelectedGame is null || value is null) return;
        GameConfigData gc = _config.Data.GetOrCreateGame(SelectedGame.Id);
        gc.ActiveProfileId = value.Id;
        gc.EnsureActiveProfile(SelectedGame.Profile.DefaultTarget);
        _config.Save();
        BindActiveProfile(gc, value);
        SyncTrayMenu();
    }

    partial void OnSelectedLaunchModeChanged(LaunchMode value)
    {
        OnPropertyChanged(nameof(IsModeAuto));
        OnPropertyChanged(nameof(IsModeSelf));
        OnPropertyChanged(nameof(IsModeTarget));
        UpdateLaunchModeHint(value);
    }

    private void UpdateLaunchModeHint(LaunchMode mode)
    {
        LaunchModeHint = mode switch
        {
            LaunchMode.BySelf => LocalizationService.Get("HintModeSelf"),
            LaunchMode.ByTarget => LocalizationService.Get("HintModeTarget"),
            _ => LocalizationService.Get("HintModeAuto")
        };
    }

    private void RebuildGameList()
    {
        Games.Clear();
        foreach (GameProfile g in GameCatalog.GetAllWithCustom(_config.Data.CustomGames))
        {
            GameConfigData gc = _config.Data.GetOrCreateGame(g.Id);
            Games.Add(new GameNavItemViewModel(g, gc.ExePath));
        }
    }

    private void SetLaunchMode(LaunchMode mode)
    {
        if (SelectedGame is null || SelectedProfile is null || SelectedLaunchMode == mode) return;
        SelectedLaunchMode = mode;
        if (_suppressCallbacks) return;
        SelectedProfile.LaunchMode = mode;
        _config.Save();
        if (ActiveTabIndex == 1) Diagnostics.Refresh();
    }

    public void ReloadFromDisk()
    {
        _config.Load();
        RebuildGameList();
        LoadIntoView();
        ShowInfo("配置已同步", "已从磁盘重新加载最新配置。", InfoBarSeverity.Informational);
    }

    private void LoadIntoView()
    {
        _suppressCallbacks = true;
        try
        {
            Settings.SyncFromConfig();
            GameNavItemViewModel targetGame = Games.FirstOrDefault(g =>
                string.Equals(g.Id, _config.Data.SelectedGameId, StringComparison.OrdinalIgnoreCase)) ?? Games[0];
            SelectGameInternal(targetGame);
        }
        finally { _suppressCallbacks = false; }
        RefreshAllStatuses();
    }

    private void SelectGameInternal(GameNavItemViewModel game)
    {
        foreach (GameNavItemViewModel g in Games) g.IsSelected = ReferenceEquals(g, game);
        SelectedGame = game;
        CanRemoveSelectedGame = game.IsCustom;

        GameConfigData gc = _config.Data.GetOrCreateGame(game.Id);
        GameExePath = gc.ExePath;
        LaunchProfilePreset active = gc.EnsureActiveProfile(game.Profile.DefaultTarget);

        Profiles.Clear();
        foreach (LaunchProfilePreset p in gc.Profiles) Profiles.Add(p);
        SelectedProfile = active;
        CanRemoveSelectedProfile = Profiles.Count > 1;

        BindActiveProfile(gc, active);
        SyncTrayMenu();
    }

    public void SelectGameById(string gameId)
    {
        GameNavItemViewModel? found = Games.FirstOrDefault(g => string.Equals(g.Id, gameId, StringComparison.OrdinalIgnoreCase));
        if (found is not null) SelectGame(found);
    }

    public void SelectProfileById(string profileId)
    {
        LaunchProfilePreset? found = Profiles.FirstOrDefault(p => string.Equals(p.Id, profileId, StringComparison.OrdinalIgnoreCase));
        if (found is not null) SelectedProfile = found;
    }

    private void SyncTrayMenu()
    {
        _tray.UpdateMenu(
            IsRedirectEnabled,
            Games.Select(g => (g.Id, g.DisplayName, ReferenceEquals(g, SelectedGame))),
            Profiles.Select(p => (p.Id, p.Name, ReferenceEquals(p, SelectedProfile))));
    }

    private void BindActiveProfile(GameConfigData gc, LaunchProfilePreset active)
    {
        SelectedLaunchMode = active.LaunchMode;
        UpdateLaunchModeHint(active.LaunchMode);
        Targets.Clear();
        foreach (TargetEntry entry in active.Targets)
        {
            Targets.Add(new TargetItemViewModel(entry, () =>
            {
                active.TargetsCustomized = true;
                _config.Save();
                if (ActiveTabIndex == 1) Diagnostics.Refresh();
            }));
        }
        if (ActiveTabIndex == 1) Diagnostics.Refresh();
    }

    [RelayCommand] private void ToggleSidebar() => IsSidebarExpanded = !IsSidebarExpanded;
    [RelayCommand] private void SelectTab(string indexStr) { if (int.TryParse(indexStr, out int idx)) ActiveTabIndex = idx; }

    [RelayCommand]
    private void SelectGame(GameNavItemViewModel? game)
    {
        if (game is null) return;
        _suppressCallbacks = true;
        try
        {
            SelectGameInternal(game);
            _config.Data.SelectedGameId = game.Id;
        }
        finally { _suppressCallbacks = false; }
        ActiveTabIndex = 0;
        _ = Task.Run(() => _config.Save());
        _ = RefreshAllStatusesAsync();
    }

    [RelayCommand]
    private void AddCustomGame()
    {
        var result = _dialogs.ShowAddCustomGame();
        if (result is null) return;

        _config.Data.CustomGames.Add(result.Value.Game);
        GameConfigData gc = _config.Data.GetOrCreateGame(result.Value.Game.Id);
        gc.ExePath = result.Value.ExePath;
        _config.Data.SelectedGameId = result.Value.Game.Id;
        _config.Save();

        RebuildGameList();
        LoadIntoView();
        ShowInfo("已添加自定义游戏", $"{result.Value.Game.DisplayName} ({result.Value.Game.ExeName})", InfoBarSeverity.Success);
    }

    [RelayCommand]
    private void RemoveCustomGame()
    {
        if (SelectedGame is null || !SelectedGame.IsCustom) return;
        string id = SelectedGame.Id;
        string name = SelectedGame.DisplayName;
        if (!_dialogs.Confirm("移除自定义游戏", $"确定要移除「{name}」及其所有启动预设吗？若已开启接管将自动恢复原生启动。"))
            return;

        GameConfigData gc = _config.Data.GetOrCreateGame(id);
        if (!string.IsNullOrWhiteSpace(gc.ExePath))
            IfeoRedirect.Disable(gc.ExePath, _stubPath);

        _config.Data.CustomGames.RemoveAll(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));
        _config.Data.Games.Remove(id);
        _config.Data.SuspendedGameIds.RemoveAll(s => string.Equals(s, id, StringComparison.OrdinalIgnoreCase));
        _config.Data.SelectedGameId = GameCatalog.Default.Id;
        _config.Save();

        RebuildGameList();
        LoadIntoView();
        ShowInfo("已移除自定义游戏", name, InfoBarSeverity.Informational);
    }

    [RelayCommand]
    private void AddProfile()
    {
        if (SelectedGame is null) return;
        GameConfigData gc = _config.Data.GetOrCreateGame(SelectedGame.Id);
        string defaultName = $"情景预设 {gc.Profiles.Count + 1}";
        string? name = _dialogs.PromptText("新建情景预设", "请输入新预设的名称（例如：日常托管、纯原生启动）：", defaultName);
        if (string.IsNullOrWhiteSpace(name)) return;

        var preset = new LaunchProfilePreset
        {
            Id = "p_" + Guid.NewGuid().ToString("N")[..6],
            Name = name,
            LaunchMode = LaunchMode.Auto,
            TargetsCustomized = true,
            Targets = []
        };
        gc.Profiles.Add(preset);
        gc.ActiveProfileId = preset.Id;
        _config.Save();

        _suppressCallbacks = true;
        try
        {
            Profiles.Add(preset);
            SelectedProfile = preset;
            CanRemoveSelectedProfile = Profiles.Count > 1;
            BindActiveProfile(gc, preset);
        }
        finally { _suppressCallbacks = false; }
        SyncTrayMenu();
        ShowInfo("已新建预设", name, InfoBarSeverity.Success);
    }

    [RelayCommand]
    private void RenameProfile()
    {
        if (SelectedGame is null || SelectedProfile is null) return;
        string? newName = _dialogs.PromptText("重命名情景预设", "请输入新的预设名称：", SelectedProfile.Name);
        if (string.IsNullOrWhiteSpace(newName) || string.Equals(newName, SelectedProfile.Name, StringComparison.Ordinal))
            return;

        SelectedProfile.Name = newName;
        _config.Save();

        // Refresh ComboBox display item cleanly
        LaunchProfilePreset current = SelectedProfile;
        int idx = Profiles.IndexOf(current);
        _suppressCallbacks = true;
        try
        {
            if (idx >= 0)
            {
                Profiles.RemoveAt(idx);
                Profiles.Insert(idx, current);
                SelectedProfile = current;
            }
        }
        finally { _suppressCallbacks = false; }
        SyncTrayMenu();
        ShowInfo("已重命名预设", newName, InfoBarSeverity.Success);
    }

    [RelayCommand]
    private void DuplicateProfile()
    {
        if (SelectedGame is null || SelectedProfile is null) return;
        GameConfigData gc = _config.Data.GetOrCreateGame(SelectedGame.Id);
        var copy = new LaunchProfilePreset
        {
            Id = "p_" + Guid.NewGuid().ToString("N")[..6],
            Name = $"{SelectedProfile.Name} - 副本",
            LaunchMode = SelectedProfile.LaunchMode,
            TargetsCustomized = true,
            Targets = [.. SelectedProfile.Targets.Select(t => t.Clone())]
        };
        gc.Profiles.Add(copy);
        gc.ActiveProfileId = copy.Id;
        _config.Save();

        _suppressCallbacks = true;
        try
        {
            Profiles.Add(copy);
            SelectedProfile = copy;
            CanRemoveSelectedProfile = Profiles.Count > 1;
            BindActiveProfile(gc, copy);
        }
        finally { _suppressCallbacks = false; }
        SyncTrayMenu();
        ShowInfo("已复制预设", copy.Name, InfoBarSeverity.Success);
    }

    [RelayCommand]
    private void RemoveProfile()
    {
        if (SelectedGame is null || SelectedProfile is null || Profiles.Count <= 1) return;
        if (!_dialogs.Confirm("删除情景预设", $"确定要删除预设「{SelectedProfile.Name}」吗？"))
            return;

        GameConfigData gc = _config.Data.GetOrCreateGame(SelectedGame.Id);
        LaunchProfilePreset toRemove = SelectedProfile;
        gc.Profiles.Remove(toRemove);
        LaunchProfilePreset next = gc.EnsureActiveProfile(SelectedGame.Profile.DefaultTarget);
        _config.Save();

        _suppressCallbacks = true;
        try
        {
            Profiles.Remove(toRemove);
            SelectedProfile = next;
            CanRemoveSelectedProfile = Profiles.Count > 1;
            BindActiveProfile(gc, next);
        }
        finally { _suppressCallbacks = false; }
        SyncTrayMenu();
    }

    [RelayCommand]
    private void ToggleRedirect()
    {
        if (SelectedGame is null) return;
        GameConfigData gc = _config.Data.GetOrCreateGame(SelectedGame.Id);
        bool wantEnable = !IsRedirectEnabled;

        if (wantEnable)
        {
            if (string.IsNullOrWhiteSpace(gc.ExePath) || !File.Exists(gc.ExePath))
            {
                ShowInfo("无法启用", $"请先配置有效的 {SelectedGame.ExeName} 路径。", InfoBarSeverity.Warning);
                RefreshAllStatuses();
                return;
            }
            if (!File.Exists(_stubPath))
            {
                ShowInfo("缺少外壳", $"未找到 {_stubPath}。", InfoBarSeverity.Error);
                RefreshAllStatuses();
                return;
            }
            if (!IfeoRedirect.Enable(gc.ExePath, _stubPath))
            {
                ShowInfo("启用失败", "写入 IFEO 注册表失败，请确认管理员权限。", InfoBarSeverity.Error);
                RefreshAllStatuses();
                return;
            }
            _config.Data.RedirectIntentOn = true;
            _config.Save();
            ShowInfo("已开启接管", SelectedGame.DisplayName, InfoBarSeverity.Success);
        }
        else
        {
            if (!IfeoRedirect.Disable(gc.ExePath, _stubPath))
            {
                ShowInfo("关闭失败", "未能移除 IFEO 键。", InfoBarSeverity.Warning);
                RefreshAllStatuses();
                return;
            }
            _config.Data.RedirectIntentOn = false;
            _config.Save();
            ShowInfo("已关闭接管", SelectedGame.DisplayName, InfoBarSeverity.Informational);
        }

        RefreshAllStatuses();
    }

    [RelayCommand]
    private void LaunchCurrentGame()
    {
        if (SelectedGame is null) return;
        GameConfigData gc = _config.Data.GetOrCreateGame(SelectedGame.Id);
        if (string.IsNullOrWhiteSpace(gc.ExePath) || !File.Exists(gc.ExePath))
        {
            ShowInfo("无法启动", $"请先配置有效的 {SelectedGame.ExeName} 路径。", InfoBarSeverity.Warning);
            return;
        }
        if (!File.Exists(_stubPath))
        {
            ShowInfo("缺少外壳", $"未找到 {_stubPath}。", InfoBarSeverity.Error);
            return;
        }

        try
        {
            var psi = new ProcessStartInfo(_stubPath)
            {
                Arguments = CommandLineQuoter.Join(["--shortcut", gc.ExePath]),
                UseShellExecute = false,
                WorkingDirectory = _config.BaseDir
            };
            using Process? _ = Process.Start(psi);
            ShowInfo("正在按预设启动", $"{SelectedGame.DisplayName} · {SelectedProfile?.Name ?? "默认预设"}", InfoBarSeverity.Success);
        }
        catch (Exception ex)
        {
            ShowInfo("启动失败", ex.Message, InfoBarSeverity.Error);
        }
    }

    [RelayCommand]
    private void TogglePauseAllRedirects()
    {
        if (HasSuspendedRedirects && !HasAnyActiveRedirect)
        {
            int restored = 0;
            foreach (string id in _config.Data.SuspendedGameIds.ToList())
            {
                GameConfigData gc = _config.Data.GetOrCreateGame(id);
                if (!string.IsNullOrWhiteSpace(gc.ExePath) && File.Exists(gc.ExePath) && File.Exists(_stubPath))
                {
                    if (IfeoRedirect.Enable(gc.ExePath, _stubPath))
                        restored++;
                }
            }
            _config.Data.SuspendedGameIds.Clear();
            _config.Save();
            RefreshAllStatuses();
            ShowInfo("已恢复全部接管", $"已恢复 {restored} 个游戏的启动重定向。", InfoBarSeverity.Success);
        }
        else
        {
            var suspended = new List<string>();
            foreach (GameProfile g in GameCatalog.GetAllWithCustom(_config.Data.CustomGames))
            {
                GameConfigData gc = _config.Data.GetOrCreateGame(g.Id);
                if (string.IsNullOrWhiteSpace(gc.ExePath)) continue;
                IfeoStatus st = IfeoRedirect.GetStatus(gc.ExePath, _stubPath);
                if (st.State == IfeoState.EnabledByUs && IfeoRedirect.Disable(gc.ExePath, _stubPath))
                    suspended.Add(g.Id);
            }
            if (suspended.Count > 0)
            {
                _config.Data.SuspendedGameIds = suspended;
                _config.Save();
                RefreshAllStatuses();
                ShowInfo("已暂停全部接管", $"已临时暂停 {suspended.Count} 个游戏的重定向，随时可一键恢复。", InfoBarSeverity.Informational);
            }
        }
    }

    [RelayCommand]
    private void CreateNoIfeoShortcut()
    {
        if (SelectedGame is null) return;
        GameConfigData gc = _config.Data.GetOrCreateGame(SelectedGame.Id);
        try
        {
            string lnk = ShortcutHelper.CreateRedirectShortcut(_stubPath, gc.ExePath, SelectedGame.DisplayName);
            ShowInfo("已生成免注册表快捷方式", Path.GetFileName(lnk), InfoBarSeverity.Success);
        }
        catch (Exception ex)
        {
            ShowInfo("生成快捷方式失败", ex.Message, InfoBarSeverity.Error);
        }
    }

    [RelayCommand]
    private void ReclaimForeignKey()
    {
        if (SelectedGame is null) return;
        GameConfigData gc = _config.Data.GetOrCreateGame(SelectedGame.Id);
        if (IfeoRedirect.Enable(gc.ExePath, _stubPath))
        {
            _config.Data.RedirectIntentOn = true;
            _config.Save();
            ShowInfo("已接管", SelectedGame.ExeName, InfoBarSeverity.Success);
            RefreshAllStatuses();
        }
        else ShowInfo("接管失败", "写入注册表失败。", InfoBarSeverity.Error);
    }

    [RelayCommand]
    private void ResumeFromYield()
    {
        _yieldMonitor.RestoreYieldedKeys(userInitiated: true);
        IsYielding = false;
        YieldRemainingText = "";
        ShowInfo("已结束让路", "已恢复先前暂撤的重定向键。", InfoBarSeverity.Success);
        RefreshAllStatuses();
    }

    [RelayCommand]
    private void AutoDetect()
    {
        _config.AutoDetectAll(overwriteExisting: false);
        _config.Save();
        RebuildGameList();
        LoadIntoView();
        ShowInfo("自动检测完成", "已扫描并更新缺失路径。", InfoBarSeverity.Success);
    }

    [RelayCommand]
    private void BrowseGameExe()
    {
        if (SelectedGame is null) return;
        string? file = _dialogs.PickOpenFile(
            $"{SelectedGame.DisplayName} ({SelectedGame.ExeName})",
            $"Executable ({SelectedGame.ExeName})|{SelectedGame.ExeName}|*.exe|*.exe");
        if (file is null) return;

        GameConfigData gc = _config.Data.GetOrCreateGame(SelectedGame.Id);
        gc.ExePath = file;
        GameExePath = file;
        SelectedGame.RefreshIcon(file);
        _config.Save();
        RefreshAllStatuses();
    }

    [RelayCommand]
    private void AddTarget()
    {
        if (SelectedGame is null || SelectedProfile is null) return;
        var entry = new TargetEntry { Enabled = true, Timing = TargetTiming.BeforeGame };
        if (!_dialogs.ShowTargetEditor(entry, isNew: true)) return;

        SelectedProfile.Targets.Add(entry);
        SelectedProfile.TargetsCustomized = true;
        _config.Save();
        Targets.Add(new TargetItemViewModel(entry, () => { _config.Save(); Diagnostics.Refresh(); }));
        if (ActiveTabIndex == 1) Diagnostics.Refresh();
    }

    [RelayCommand]
    private void DiscoverTools()
    {
        if (SelectedGame is null || SelectedProfile is null) return;
        List<DiscoveredTool> found = KnownToolsDetector.Discover(SelectedGame.Id, _config.Data.CustomToolRules);
        if (found.Count == 0)
        {
            ShowInfo("未发现对应工具", $"未在常见目录检测到适用于「{SelectedGame.DisplayName}」的常见工具，请点击「添加目标」手动添加。", InfoBarSeverity.Informational);
            return;
        }

        int added = 0;
        foreach (DiscoveredTool tool in found)
        {
            if (SelectedProfile.Targets.Any(t => string.Equals(t.Path, tool.Path, StringComparison.OrdinalIgnoreCase)))
                continue;

            var entry = new TargetEntry
            {
                Path = tool.Path,
                EffectiveTiming = tool.SuggestedTiming,
                DelaySeconds = tool.SuggestedDelaySec,
                WindowStyle = tool.SuggestedWindowStyle,
                Enabled = true
            };
            SelectedProfile.Targets.Add(entry);
            Targets.Add(new TargetItemViewModel(entry, () => { _config.Save(); Diagnostics.Refresh(); }));
            added++;
        }

        if (added > 0)
        {
            SelectedProfile.TargetsCustomized = true;
            _config.Save();
            if (ActiveTabIndex == 1) Diagnostics.Refresh();
            ShowInfo("工具识别完成", $"已为「{SelectedGame.DisplayName}」自动添加 {added} 个本机工具。", InfoBarSeverity.Success);
        }
        else ShowInfo("无需重复添加", $"已检测到 {found.Count} 个适用于「{SelectedGame.DisplayName}」的工具，均已存在于当前预设中。", InfoBarSeverity.Informational);
    }

    [RelayCommand]
    private void TestTarget(TargetItemViewModel? item)
    {
        if (item is null || string.IsNullOrWhiteSpace(item.Path)) return;
        try
        {
            if (LaunchTarget.IsUri(item.Path))
            {
                using Process? _ = Process.Start(new ProcessStartInfo(item.Path) { UseShellExecute = true });
            }
            else
            {
                ProcessWindowStyle winStyle = item.WindowStyle switch
                {
                    TargetWindowStyle.Minimized => ProcessWindowStyle.Minimized,
                    TargetWindowStyle.Hidden => ProcessWindowStyle.Hidden,
                    _ => ProcessWindowStyle.Normal
                };
                bool hiddenOrConsole = ExeKind.IsConsole(item.Path) || item.WindowStyle == TargetWindowStyle.Hidden;
                var psi = new ProcessStartInfo(item.Path)
                {
                    Arguments = item.Args ?? "",
                    WorkingDirectory = Path.GetDirectoryName(item.Path) ?? "",
                    WindowStyle = winStyle,
                    UseShellExecute = !hiddenOrConsole,
                    CreateNoWindow = hiddenOrConsole
                };
                using Process? _ = Process.Start(psi);
            }
            ShowInfo("试运行已触发", item.DisplayName, InfoBarSeverity.Success);
        }
        catch (Exception ex)
        {
            ShowInfo("试运行失败", $"{item.DisplayName}: {ex.Message}", InfoBarSeverity.Error);
        }
    }

    [RelayCommand]
    private void OpenTargetFolder(TargetItemViewModel? item)
    {
        if (item is null || string.IsNullOrWhiteSpace(item.Path) || LaunchTarget.IsUri(item.Path)) return;
        try
        {
            string trimmed = item.Path.Trim().Trim('"');
            if (File.Exists(trimmed))
            {
                using Process? _ = Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{trimmed}\"") { UseShellExecute = true });
                return;
            }
            string? dir = Path.GetDirectoryName(trimmed);
            if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
            {
                using Process? _ = Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
                return;
            }
            ShowInfo("目录不存在", $"未找到目标所在目录：{trimmed}", InfoBarSeverity.Warning);
        }
        catch (Exception ex)
        {
            ShowInfo("打开目录失败", ex.Message, InfoBarSeverity.Error);
        }
    }

    [RelayCommand]
    private void EditTarget(TargetItemViewModel? item)
    {
        if (SelectedGame is null || SelectedProfile is null || item is null) return;
        TargetEntry copy = item.Model.Clone();
        if (!_dialogs.ShowTargetEditor(copy, isNew: false)) return;

        item.Model.Path = copy.Path;
        item.Model.Args = copy.Args;
        item.Model.EffectiveTiming = copy.EffectiveTiming;
        item.Model.DelaySeconds = copy.DelaySeconds;
        item.Model.CloseOnGameExit = copy.CloseOnGameExit;
        item.Model.WindowStyle = copy.WindowStyle;
        item.RefreshFromModel();
        SelectedProfile.TargetsCustomized = true;
        _config.Save();
        if (ActiveTabIndex == 1) Diagnostics.Refresh();
    }

    [RelayCommand]
    private void RemoveTarget(TargetItemViewModel? item)
    {
        if (SelectedGame is null || SelectedProfile is null || item is null) return;
        int idx = Targets.IndexOf(item);
        _lastRemovedTarget = item.Model.Clone();
        _lastRemovedTargetIndex = idx >= 0 ? idx : SelectedProfile.Targets.Count;
        _lastRemovedTargetGameId = SelectedGame.Id;
        _lastRemovedTargetProfileId = SelectedProfile.Id;

        SelectedProfile.Targets.Remove(item.Model);
        SelectedProfile.TargetsCustomized = true;
        Targets.Remove(item);
        _config.Save();
        if (ActiveTabIndex == 1) Diagnostics.Refresh();

        ShowInfo("已移除目标", $"已移除「{item.DisplayName}」，点击右侧可立即撤销。", InfoBarSeverity.Informational, allowUndo: true);
    }

    [RelayCommand]
    private void UndoRemoveTarget()
    {
        if (_lastRemovedTarget is null || string.IsNullOrEmpty(_lastRemovedTargetGameId) || string.IsNullOrEmpty(_lastRemovedTargetProfileId))
            return;

        GameConfigData gc = _config.Data.GetOrCreateGame(_lastRemovedTargetGameId);
        LaunchProfilePreset? preset = gc.Profiles.FirstOrDefault(p =>
            string.Equals(p.Id, _lastRemovedTargetProfileId, StringComparison.OrdinalIgnoreCase));
        if (preset is null)
        {
            CanUndoRemoveTarget = false;
            return;
        }

        int insertIdx = Math.Clamp(_lastRemovedTargetIndex, 0, preset.Targets.Count);
        TargetEntry restored = _lastRemovedTarget.Clone();
        preset.Targets.Insert(insertIdx, restored);
        preset.TargetsCustomized = true;
        _config.Save();

        if (SelectedGame is not null && SelectedProfile is not null &&
            string.Equals(SelectedGame.Id, _lastRemovedTargetGameId, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(SelectedProfile.Id, _lastRemovedTargetProfileId, StringComparison.OrdinalIgnoreCase))
        {
            var vm = new TargetItemViewModel(restored, () => { _config.Save(); Diagnostics.Refresh(); });
            Targets.Insert(Math.Clamp(insertIdx, 0, Targets.Count), vm);
        }

        _lastRemovedTarget = null;
        CanUndoRemoveTarget = false;
        if (ActiveTabIndex == 1) Diagnostics.Refresh();
        ShowInfo("已撤销删除", $"已恢复目标「{restored.Display}」。", InfoBarSeverity.Success);
    }

    public bool MoveTargetLive(int oldIndex, int newIndex)
    {
        if (SelectedGame is null || SelectedProfile is null) return false;
        if (oldIndex < 0 || newIndex < 0 || oldIndex >= Targets.Count || newIndex >= Targets.Count || oldIndex == newIndex)
            return false;

        TargetEntry model = SelectedProfile.Targets[oldIndex];
        SelectedProfile.Targets.RemoveAt(oldIndex);
        SelectedProfile.Targets.Insert(newIndex, model);
        Targets.Move(oldIndex, newIndex);
        SelectedProfile.TargetsCustomized = true;
        return true;
    }

    public void CommitTargetReorder()
    {
        if (SelectedGame is null || SelectedProfile is null) return;
        SelectedProfile.TargetsCustomized = true;
        _config.Save();
    }

    public void ReorderTarget(int oldIndex, int newIndex)
    {
        if (MoveTargetLive(oldIndex, newIndex))
            CommitTargetReorder();
    }

    [RelayCommand] private void MoveTargetUp(TargetItemViewModel? item) { if (item is not null) ReorderTarget(Targets.IndexOf(item), Targets.IndexOf(item) - 1); }
    [RelayCommand] private void MoveTargetDown(TargetItemViewModel? item) { if (item is not null) ReorderTarget(Targets.IndexOf(item), Targets.IndexOf(item) + 1); }

    private void CleanDanglingOnStartup()
    {
        int cleaned = 0;
        foreach (GameProfile g in GameCatalog.GetAllWithCustom(_config.Data.CustomGames))
        {
            GameConfigData gc = _config.Data.GetOrCreateGame(g.Id);
            if (!string.IsNullOrWhiteSpace(gc.ExePath) && IfeoRedirect.RemoveDangling(gc.ExePath))
                cleaned++;
        }
        if (cleaned > 0)
            ShowInfo("已自动修复", $"已清理 {cleaned} 条失效跳转键。", InfoBarSeverity.Warning);
    }

    private sealed record PollStatusSnapshot(bool Handoff, Dictionary<string, (bool Configured, IfeoState State)> Games, bool SelectedGameRunning);

    private PollStatusSnapshot CaptureStatusSnapshotOffUiThread()
    {
        bool handoff = HandoffTracker.IsHandoffInProgress();
        var states = new Dictionary<string, (bool Configured, IfeoState State)>(StringComparer.OrdinalIgnoreCase);
        string? selId = SelectedGame?.Id, selExe = null;
        string selFallback = SelectedGame?.ExeName ?? "";
        foreach (GameProfile g in GameCatalog.GetAllWithCustom(_config.Data.CustomGames))
        {
            GameConfigData gc = _config.Data.GetOrCreateGame(g.Id);
            states[g.Id] = (!string.IsNullOrWhiteSpace(gc.ExePath) && File.Exists(gc.ExePath), IfeoRedirect.GetStatus(gc.ExePath, _stubPath).State);
            if (string.Equals(g.Id, selId, StringComparison.OrdinalIgnoreCase)) selExe = gc.ExePath;
        }
        return new(handoff, states, selId is not null && CheckGameRunning(selExe, selFallback));
    }

    private async Task RunPollLoopAsync()
    {
        int tickCount = 0;
        try
        {
            while (await _pollTimer.WaitForNextTickAsync(_pollCts.Token).ConfigureAwait(false))
            {
                if (_disposed) break;
                tickCount++;
                YieldTickResult yr = _yieldMonitor.Poll();
                bool yieldChanged = yr.IsYielding != IsYielding || yr.JustRestored || !string.IsNullOrEmpty(yr.NewlyYieldedParent);

                if (_isMinimized)
                {
                    if (yieldChanged && System.Windows.Application.Current is { } appMin)
                        await appMin.Dispatcher.InvokeAsync(() => { if (!_disposed) ApplyYieldTick(yr, null); });
                    continue;
                }

                // Offload process enumeration, registry, and disk I/O to background thread (every ~1.8s or on state change)
                PollStatusSnapshot? snap = (yieldChanged || yr.IsYielding || tickCount % 3 == 0) ? CaptureStatusSnapshotOffUiThread() : null;
                if (snap is null && !yieldChanged) continue;
                if (System.Windows.Application.Current is not { } app) break;
                await app.Dispatcher.InvokeAsync(() => { if (!_disposed) ApplyYieldTick(yr, snap); }, System.Windows.Threading.DispatcherPriority.Background);
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
    }

    private void ApplyYieldTick(YieldTickResult yr, PollStatusSnapshot? snapshot)
    {
        IsYielding = yr.IsYielding;
        YieldRemainingText = !yr.IsYielding
            ? ""
            : yr.IsProactive
                ? (yr.ProactiveGraceSeconds > 0 ? $"即将恢复 · {yr.ProactiveGraceSeconds}s" : $"主动让路 · {yr.RemainingText}")
                : $"{LocalizationService.Get("StatusYielding")} · {yr.RemainingText}";

        if (!string.IsNullOrEmpty(yr.NewlyYieldedParent) && !_isMinimized)
        {
            if (yr.IsProactive)
                ShowInfo("已主动预让路", $"检测到第三方启动器（{yr.NewlyYieldedParent}）已打开，已暂撤重定向确保直接注入生效；关闭或最小化后自动恢复。", InfoBarSeverity.Informational);
            else
                ShowInfo("检测到第三方启动器直启", $"已自动让路 10 分钟（{yr.NewlyYieldedParent}）。", InfoBarSeverity.Informational);
        }

        if (snapshot is not null)
        {
            ApplyStatusSnapshot(snapshot);
        }
        else
        {
            SyncTrayMenu();
            if (SelectedGame is not null)
                _tray.UpdateTooltipIfVisible(IsYielding ? $"HOYORedirectX · {YieldRemainingText}" : $"HOYORedirectX · {SelectedGame.DisplayName}");
        }
    }

    private void RefreshAllStatuses() => ApplyStatusSnapshot(CaptureStatusSnapshotOffUiThread());

    private async Task RefreshAllStatusesAsync()
    {
        PollStatusSnapshot snap = await Task.Run(CaptureStatusSnapshotOffUiThread).ConfigureAwait(false);
        if (_disposed || System.Windows.Application.Current is not { } app) return;
        await app.Dispatcher.InvokeAsync(() => { if (!_disposed) ApplyStatusSnapshot(snap); }, System.Windows.Threading.DispatcherPriority.Background);
    }

    private void ApplyStatusSnapshot(PollStatusSnapshot snap)
    {
        bool handoff = snap.Handoff;
        IsHandoffActive = handoff;

        bool anyActive = false;
        foreach (GameNavItemViewModel nav in Games)
        {
            if (snap.Games.TryGetValue(nav.Id, out var gs))
            {
                nav.IsConfigured = gs.Configured;
                if (!(handoff && nav.IfeoState == IfeoState.EnabledByUs && gs.State == IfeoState.Disabled))
                    nav.IfeoState = gs.State;
            }
            if (nav.IfeoState == IfeoState.EnabledByUs) anyActive = true;
        }
        HasAnyActiveRedirect = anyActive;
        HasSuspendedRedirects = _config.Data.SuspendedGameIds.Count > 0;

        if (SelectedGame is null) return;
        IfeoState selState = snap.Games.TryGetValue(SelectedGame.Id, out var s) ? s.State : IfeoState.Disabled;

        if (!(handoff && IsRedirectEnabled && selState == IfeoState.Disabled))
            IsRedirectEnabled = selState == IfeoState.EnabledByUs;

        SyncTrayMenu();

        IsOwnedByOther = selState == IfeoState.OwnedByOther;
        IsGameRunning = snap.SelectedGameRunning;

        if (IsYielding)
        {
            StatusPillText = YieldRemainingText;
            StatusPillColor = "#D9854C";
            StatusPillTooltip = YieldRemainingText.StartsWith("主动让路", StringComparison.Ordinal) || YieldRemainingText.StartsWith("即将恢复", StringComparison.Ordinal)
                ? "检测到第三方启动器窗口已打开，已提前暂撤重定向确保直接注入生效；关闭或最小化该启动器后自动恢复，也可点击右侧「立即恢复」。"
                : "检测到第三方启动器直启，已暂撤重定向 10 分钟；到期后自动恢复，也可点击右侧「立即恢复」。";
        }
        else if (handoff)
        {
            StatusPillText = LocalizationService.Get("StatusHandoff");
            StatusPillColor = "#4F8EDB";
            StatusPillTooltip = "正在执行启动交接：已临时摘除重定向并拉起前置工具，待游戏启动后自动恢复。";
        }
        else if (IsOwnedByOther)
        {
            StatusPillText = LocalizationService.Get("StatusForeign");
            StatusPillColor = "#D99B43";
            StatusPillTooltip = "当前游戏的 IFEO 键指向其他程序，点击右侧「一键接管」可切换为本程序。";
        }
        else if (IsRedirectEnabled)
        {
            StatusPillText = LocalizationService.Get(IsGameRunning ? "StatusRunning" : "StatusWaiting");
            StatusPillColor = "#3AA76D";
            StatusPillTooltip = "接管已生效：从官方启动器或本程序内启动均无缝交接；保持本程序在托盘驻留时，直接打开第三方启动器会自动提前预让路。";
        }
        else
        {
            StatusPillText = LocalizationService.Get("StatusDisabled");
            StatusPillColor = "#6E7B8B";
            StatusPillTooltip = "当前未开启接管：官方启动器将按原样直接启动游戏。";
        }

        if (ActiveTabIndex == 1) Diagnostics.Refresh();
    }

    private static bool CheckGameRunning(string? exePath, string fallbackExeName)
    {
        string name = !string.IsNullOrWhiteSpace(exePath)
            ? Path.GetFileNameWithoutExtension(exePath)
            : Path.GetFileNameWithoutExtension(fallbackExeName);
        if (string.IsNullOrWhiteSpace(name)) return false;
        try
        {
            Process[] procs = Process.GetProcessesByName(name);
            bool running = procs.Length > 0;
            foreach (Process p in procs) p.Dispose();
            return running;
        }
        catch { return false; }
    }

    partial void OnIsInfoOpenChanged(bool value)
    {
        if (!value)
            CancelInfoDismissTimer();
    }

    private void CancelInfoDismissTimer()
    {
        try { _infoDismissCts?.Cancel(); } catch (ObjectDisposedException) { }
        _infoDismissCts?.Dispose();
        _infoDismissCts = null;
    }

    private void ShowInfo(string title, string message, InfoBarSeverity severity)
        => ShowInfo(title, message, severity, allowUndo: false);

    private void ShowInfo(string title, string message, InfoBarSeverity severity, bool allowUndo)
    {
        CancelInfoDismissTimer();

        InfoTitle = title;
        InfoMessage = message;
        InfoSeverity = severity;
        CanUndoRemoveTarget = allowUndo;
        IsInfoOpen = true;

        // Error banners stay visible until dismissed so users never miss failure details.
        // Undoable delete banners stay for 8s, warnings for 6s, success/info for 4s.
        if (severity == InfoBarSeverity.Error) return;

        TimeSpan delay = allowUndo
            ? TimeSpan.FromSeconds(8)
            : severity == InfoBarSeverity.Warning
                ? TimeSpan.FromSeconds(6)
                : TimeSpan.FromSeconds(4);

        var cts = new CancellationTokenSource();
        _infoDismissCts = cts;
        _ = AutoDismissInfoAsync(delay, cts);
    }

    private async Task AutoDismissInfoAsync(TimeSpan delay, CancellationTokenSource cts)
    {
        try
        {
            await Task.Delay(delay, cts.Token);
            if (_disposed || cts.IsCancellationRequested || !ReferenceEquals(_infoDismissCts, cts))
                return;
            IsInfoOpen = false;
            CanUndoRemoveTarget = false;
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        LocalizationService.LanguageChanged -= OnLanguageChanged;
        CancelInfoDismissTimer();
        Settings.Dispose();
        try { _pollCts.Cancel(); } catch (ObjectDisposedException) { }
        _yieldMonitor.RestoreProactiveYieldOnExit();
        _pollTimer.Dispose();
        _pollCts.Dispose();
        GC.SuppressFinalize(this);
    }
}
