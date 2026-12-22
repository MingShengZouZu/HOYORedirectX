using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HOYORedirectX.App.Services;
using HOYORedirectX.Core;
using HOYORedirectX.Core.Config;
using HOYORedirectX.Core.Runtime;
using HOYORedirectX.Core.Update;
using Wpf.Ui.Controls;

namespace HOYORedirectX.App.ViewModels;

public sealed partial class SettingsViewModel : ObservableObject, IDisposable
{
    private readonly ConfigService _config;
    private readonly IDialogService _dialogs;
    private readonly TrayService _tray;
    private readonly Action _onConfigImported;
    private readonly Action<string, string, InfoBarSeverity> _notify;
    private bool _suppress;
    private UpdateInfo? _latestUpdate;
    private CancellationTokenSource? _downloadCts;

    [ObservableProperty] private string _launcherDir = "";
    [ObservableProperty] private int _afterTimeoutSec = 300;
    [ObservableProperty] private string _themeMode = "system";
    [ObservableProperty] private string _language = "zh-CN";
    [ObservableProperty] private bool _minimizeToTray;
    [ObservableProperty] private bool _autoStartOnBoot;
    [ObservableProperty] private string _closeButtonAction = "ask";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowCustomMirrorRow))]
    private string _updateChannel = UpdateChecker.ChannelAuto;
    [ObservableProperty] private string _customUpdateMirror = "";

    public bool ShowCustomMirrorRow => !string.Equals(UpdateChannel, UpdateChecker.ChannelDirect, StringComparison.OrdinalIgnoreCase);

    [ObservableProperty] private string _updateStatusText = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCheckUpdate))]
    private bool _isCheckingUpdate;
    [ObservableProperty] private bool _hasAvailableUpdate;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCheckUpdate))]
    private bool _isDownloadingUpdate;
    [ObservableProperty] private double _updateProgress;

    public bool CanCheckUpdate => !IsCheckingUpdate && !IsDownloadingUpdate;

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
            UpdateChannel = string.IsNullOrWhiteSpace(_config.Data.UpdateChannel) ? UpdateChecker.ChannelAuto : _config.Data.UpdateChannel;
            CustomUpdateMirror = _config.Data.CustomUpdateMirror ?? "";

            bool actualAutoStart = StartupManager.IsEnabled();
            AutoStartOnBoot = actualAutoStart;
            if (_config.Data.AutoStartOnBoot != actualAutoStart)
            {
                _config.Data.AutoStartOnBoot = actualAutoStart;
                _config.Save();
            }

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

    partial void OnAutoStartOnBootChanged(bool value)
    {
        if (_suppress) return;

        if (value)
        {
            string exePath = Environment.ProcessPath ?? Path.Combine(_config.BaseDir, AppInfo.AppExe);
            (bool ok, string? err) = StartupManager.Enable(exePath);
            if (!ok)
            {
                _suppress = true;
                AutoStartOnBoot = false;
                _suppress = false;
                _notify("开启开机自启失败", err ?? "注册系统计划任务失败，请确认管理员权限。", InfoBarSeverity.Error);
                return;
            }

            _config.Data.AutoStartOnBoot = true;
            _config.Save();
            _notify("已开启开机自启", "下次登录系统后将自动留在右下角托盘，不弹出窗口。", InfoBarSeverity.Success);
        }
        else
        {
            (bool ok, string? err) = StartupManager.Disable();
            if (!ok)
            {
                _suppress = true;
                AutoStartOnBoot = true;
                _suppress = false;
                _notify("关闭开机自启失败", err ?? "删除计划任务失败。", InfoBarSeverity.Error);
                return;
            }

            _config.Data.AutoStartOnBoot = false;
            _config.Save();
            _notify("已关闭开机自启", "已移除系统开机启动任务。", InfoBarSeverity.Informational);
        }
    }

    partial void OnCloseButtonActionChanged(string value)
    {
        if (_suppress) return;
        _config.Data.CloseButtonAction = value;
        _config.Save();
    }

    partial void OnUpdateChannelChanged(string value)
    {
        if (_suppress) return;
        _config.Data.UpdateChannel = string.IsNullOrWhiteSpace(value) ? UpdateChecker.ChannelAuto : value;
        _config.Save();
    }

    partial void OnCustomUpdateMirrorChanged(string value)
    {
        if (_suppress) return;
        string trimmed = (value ?? "").Trim();
        if (!string.IsNullOrEmpty(trimmed) && UpdateChecker.NormalizeMirrorPrefix(trimmed) is null)
        {
            _notify("加速前缀格式无效", "请输入 https:// 开头的地址（如 https://gh-proxy.com/），或留空使用内置节点。", InfoBarSeverity.Warning);
            return;
        }
        _config.Data.CustomUpdateMirror = trimmed;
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
        string channel = _config.Data.UpdateChannel;
        string customMirror = _config.Data.CustomUpdateMirror;
        UpdateStatusText = channel == UpdateChecker.ChannelDirect
            ? "正在直连 GitHub 检查更新…"
            : "正在通过国内加速线路检查更新…";
        try
        {
            UpdateInfo? info = await UpdateChecker.CheckAsync(channel, customMirror);
            _config.Data.LastUpdateCheckUtcTicks = DateTime.UtcNow.Ticks;
            _config.Save();

            if (info is null)
            {
                UpdateStatusText = silentIfUpToDate
                    ? LocalizationService.Get("UpdateIdle")
                    : "检查更新失败（所有更新线路均不可达，可切换线路或稍后重试）。";
                return;
            }

            if (info.IsNewer)
            {
                _latestUpdate = info;
                HasAvailableUpdate = true;
                UpdateStatusText = $"v{info.Version} 可用（当前 v{AppInfo.Version}）· {info.SourceLabel}";
                _notify("发现新版本", $"HOYORedirectX v{info.Version} 已发布 · {info.SourceLabel}。", InfoBarSeverity.Informational);
            }
            else
            {
                HasAvailableUpdate = false;
                UpdateStatusText = $"v{AppInfo.Version} 已是最新 · {info.SourceLabel}";
                if (!silentIfUpToDate)
                    _notify("已是最新", $"当前版本 v{AppInfo.Version} 已是最新。", InfoBarSeverity.Success);
            }
        }
        finally { IsCheckingUpdate = false; }
    }

    [RelayCommand]
    private void CancelUpdateDownload()
    {
        try { _downloadCts?.Cancel(); } catch (ObjectDisposedException) { }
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

        string channel = _config.Data.UpdateChannel;
        string customMirror = _config.Data.CustomUpdateMirror;

        IsDownloadingUpdate = true;
        UpdateProgress = 0;
        UpdateStatusText = "正在获取 SHA-256 校验清单…";
        _downloadCts?.Dispose();
        _downloadCts = new CancellationTokenSource();
        CancellationToken ct = _downloadCts.Token;

        try
        {
            string? sums = await UpdateChecker.DownloadSumsAsync(_latestUpdate, channel, customMirror, ct: ct);
            if (sums is null)
            {
                UpdateStatusText = "获取校验清单失败，请切换更新线路或稍后重试。";
                return;
            }

            var progress = new Progress<UpdateDownloadProgress>(p =>
            {
                UpdateProgress = p.Fraction * 100.0;
                string downloadedMb = (p.DownloadedBytes / (1024.0 * 1024.0)).ToString("0.0");
                string totalPart = p.TotalBytes is > 0
                    ? $" / {p.TotalBytes.Value / (1024.0 * 1024.0):0.0} MB"
                    : "";
                string speedPart = p.BytesPerSecond >= 1024 * 1024
                    ? $"{p.BytesPerSecond / (1024.0 * 1024.0):0.0} MB/s"
                    : $"{p.BytesPerSecond / 1024.0:0} KB/s";
                UpdateStatusText = $"正在下载（{p.SourceLabel}）· {UpdateProgress:0}% · {downloadedMb}{totalPart} · {speedPart}";
            });

            string? file = await UpdateChecker.DownloadSetupAsync(_latestUpdate, progress, channel, customMirror, ct: ct);
            if (file is null)
            {
                UpdateStatusText = "下载安装包失败，请切换更新线路或稍后重试。";
                return;
            }

            if (!UpdateChecker.Verify(file, _latestUpdate.SetupAssetName ?? AppInfo.SetupExe, sums))
            {
                try { File.Delete(file); } catch { }
                UpdateStatusText = "SHA-256 校验未通过，已中止安装！";
                _notify("校验失败", "安装包哈希与 SHA256SUMS.txt 不匹配。", InfoBarSeverity.Error);
                return;
            }

            UpdateProgress = 100;
            UpdateStatusText = "SHA-256 校验通过，正在启动安装程序…";
            using Process? _ = Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
            System.Windows.Application.Current.Shutdown();
        }
        catch (OperationCanceledException)
        {
            UpdateStatusText = "已取消下载。";
        }
        catch (Exception ex)
        {
            UpdateStatusText = $"更新失败：{ex.Message}";
        }
        finally
        {
            IsDownloadingUpdate = false;
            _downloadCts?.Dispose();
            _downloadCts = null;
        }
    }

    public void Dispose()
    {
        try { _downloadCts?.Cancel(); } catch (ObjectDisposedException) { }
        _downloadCts?.Dispose();
        _downloadCts = null;
    }
}
