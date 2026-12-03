using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HOYORedirectX.App.Services;
using HOYORedirectX.Core;
using HOYORedirectX.Core.Config;
using HOYORedirectX.Core.Update;
using Wpf.Ui.Controls;

namespace HOYORedirectX.App.ViewModels;

public partial class SettingsViewModel : ObservableObject
{
    private readonly ConfigService _config;
    private readonly IDialogService _dialogs;
    private readonly TrayService _tray;
    private readonly Action _onConfigImported;
    private readonly Action<string, string, InfoBarSeverity> _notify;
    private bool _suppress;
    private UpdateInfo? _latestUpdate;

    [ObservableProperty] private string _launcherDir = "";
    [ObservableProperty] private int _afterTimeoutSec = 300;
    [ObservableProperty] private string _themeMode = "system";
    [ObservableProperty] private string _language = "zh-CN";
    [ObservableProperty] private bool _minimizeToTray;
    [ObservableProperty] private string _closeButtonAction = "ask";

    [ObservableProperty] private string _updateStatusText = "";
    [ObservableProperty] private bool _isCheckingUpdate;
    [ObservableProperty] private bool _hasAvailableUpdate;
    [ObservableProperty] private bool _isDownloadingUpdate;
    [ObservableProperty] private double _updateProgress;

    public SettingsViewModel(
        ConfigService config,
        IDialogService dialogs,
        TrayService tray,
        Action onConfigImported,
        Action<string, string, InfoBarSeverity> notify)
    {
        _config = config;
        _dialogs = dialogs;
        _tray = tray;
        _onConfigImported = onConfigImported;
        _notify = notify;
        UpdateStatusText = LocalizationService.Get("UpdateIdle");
    }

    public void SyncFromConfig()
    {
        _suppress = true;
        try
        {
            LauncherDir = _config.Data.LauncherDir;
            AfterTimeoutSec = _config.Data.AfterTimeoutSec;
            ThemeMode = _config.Data.ThemeMode;
            Language = _config.Data.Language;
            MinimizeToTray = _config.Data.MinimizeToTray;
            CloseButtonAction = string.IsNullOrWhiteSpace(_config.Data.CloseButtonAction) ? "ask" : _config.Data.CloseButtonAction;
            _tray.SetVisible(MinimizeToTray);
        }
        finally { _suppress = false; }
    }

    partial void OnThemeModeChanged(string value)
    {
        if (_suppress) return;
        _config.Data.ThemeMode = value;
        _config.Save();
        App.ApplyTheme(value);
    }

    partial void OnLanguageChanged(string value)
    {
        if (_suppress) return;
        _config.Data.Language = value;
        _config.Save();
        LocalizationService.Apply(value);
    }

    partial void OnMinimizeToTrayChanged(bool value)
    {
        if (_suppress) return;
        _config.Data.MinimizeToTray = value;
        _config.Save();
        _tray.SetVisible(value);
    }

    partial void OnCloseButtonActionChanged(string value)
    {
        if (_suppress) return;
        _config.Data.CloseButtonAction = value;
        _config.Save();
    }

    partial void OnAfterTimeoutSecChanged(int value)
    {
        if (_suppress) return;
        int clamped = Math.Clamp(value, 30, 3600);
        if (clamped != value) { AfterTimeoutSec = clamped; return; }
        _config.Data.AfterTimeoutSec = clamped;
        _config.Save();
    }

    [RelayCommand]
    private void BrowseLauncherDir()
    {
        string? folder = _dialogs.PickFolder(LocalizationService.Get("LabelLauncherDir"));
        if (folder is null) return;
        _config.Data.LauncherDir = folder;
        LauncherDir = folder;
        _config.Save();
    }

    [RelayCommand]
    private void ExportConfig()
    {
        string? file = _dialogs.PickSaveFile("导出 HOYORedirectX 配置", "JSON (*.json)|*.json", "HOYORedirectX-config.json");
        if (file is null) return;
        if (_config.ExportTo(file))
            _notify("导出成功", $"配置已导出到 {file}", InfoBarSeverity.Success);
        else
            _notify("导出失败", "写入目标文件失败，请检查权限。", InfoBarSeverity.Error);
    }

    [RelayCommand]
    private void ImportConfig()
    {
        string? file = _dialogs.PickOpenFile("导入 HOYORedirectX 配置", "配置文件 (*.json;*.ini)|*.json;*.ini|所有文件 (*.*)|*.*");
        if (file is null) return;
        if (_config.ImportFrom(file, out string? error))
        {
            _onConfigImported();
            _notify("导入成功", "已加载并应用导入的配置。", InfoBarSeverity.Success);
        }
        else
        {
            _notify("导入失败", error ?? "文件格式无效。", InfoBarSeverity.Error);
        }
    }

    [RelayCommand]
    private Task CheckUpdateAsync() => CheckUpdateCoreAsync(silentIfUpToDate: false);

    public async Task CheckUpdateCoreAsync(bool silentIfUpToDate)
    {
        if (IsCheckingUpdate) return;
        IsCheckingUpdate = true;
        UpdateStatusText = "正在检查 GitHub Releases…";
        try
        {
            UpdateInfo? info = await UpdateChecker.CheckAsync();
            _config.Data.LastUpdateCheckUtcTicks = DateTime.UtcNow.Ticks;
            _config.Save();

            if (info is null)
            {
                UpdateStatusText = silentIfUpToDate ? LocalizationService.Get("UpdateIdle") : "检查更新失败（网络不可达或仓库暂无 Release）。";
                return;
            }

            if (info.IsNewer)
            {
                _latestUpdate = info;
                HasAvailableUpdate = true;
                UpdateStatusText = $"v{info.Version} 可用（当前 v{AppInfo.Version}）";
                _notify("发现新版本", $"HOYORedirectX v{info.Version} 已发布。", InfoBarSeverity.Informational);
            }
            else
            {
                HasAvailableUpdate = false;
                UpdateStatusText = $"v{AppInfo.Version} 已是最新";
                if (!silentIfUpToDate)
                    _notify("已是最新", $"当前版本 v{AppInfo.Version} 已是最新。", InfoBarSeverity.Success);
            }
        }
        finally { IsCheckingUpdate = false; }
    }

    [RelayCommand]
    private async Task DownloadAndInstallUpdateAsync()
    {
        if (_latestUpdate is null || IsDownloadingUpdate) return;
        if (string.IsNullOrEmpty(_latestUpdate.SetupUrl) || string.IsNullOrEmpty(_latestUpdate.SumsUrl))
        {
            try { using Process? _ = Process.Start(new ProcessStartInfo(_latestUpdate.PageUrl) { UseShellExecute = true }); } catch { }
            return;
        }

        IsDownloadingUpdate = true;
        UpdateProgress = 0;
        UpdateStatusText = "正在下载安装包与校验清单…";
        try
        {
            var progress = new Progress<double>(p => UpdateProgress = p * 100);
            string? sums = await UpdateChecker.DownloadSumsAsync(_latestUpdate);
            string? file = await UpdateChecker.DownloadSetupAsync(_latestUpdate, progress);

            if (file is null || sums is null)
            {
                UpdateStatusText = "下载失败，请稍后重试。";
                return;
            }

            if (!UpdateChecker.Verify(file, _latestUpdate.SetupAssetName ?? AppInfo.SetupExe, sums))
            {
                try { File.Delete(file); } catch { }
                UpdateStatusText = "SHA-256 校验未通过，已中止安装！";
                _notify("校验失败", "安装包哈希与 SHA256SUMS.txt 不匹配。", InfoBarSeverity.Error);
                return;
            }

            UpdateStatusText = "SHA-256 校验通过，正在启动安装程序…";
            using Process? _ = Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
            System.Windows.Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            UpdateStatusText = $"更新失败：{ex.Message}";
        }
        finally { IsDownloadingUpdate = false; }
    }
}
