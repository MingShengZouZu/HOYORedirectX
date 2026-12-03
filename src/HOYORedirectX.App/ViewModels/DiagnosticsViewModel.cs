using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HOYORedirectX.Core.Config;
using HOYORedirectX.Core.Diagnostics;
using HOYORedirectX.Core.Games;
using HOYORedirectX.Core.Redirect;
using Wpf.Ui.Controls;

namespace HOYORedirectX.App.ViewModels;

public partial class DiagnosticsViewModel(
    ConfigService config,
    Func<string?> getSelectedGameId,
    Action onConfigChanged,
    Action<string, string, InfoBarSeverity> notify) : ObservableObject
{
    public ObservableCollection<SelfCheckItem> SelfChecks { get; } = [];

    public void Refresh()
    {
        string? gameId = getSelectedGameId();
        if (string.IsNullOrEmpty(gameId)) return;
        SelfChecks.Clear();
        foreach (SelfCheckItem item in config.RunSelfCheck(gameId))
            SelfChecks.Add(item);
    }

    [RelayCommand]
    private void AutoDetectAll()
    {
        config.AutoDetectAll(overwriteExisting: false);
        config.Save();
        onConfigChanged();
        notify("自动检测完成", "已扫描注册表与常见目录并更新缺失路径。", InfoBarSeverity.Success);
    }

    [RelayCommand]
    private void CleanDanglingKeys()
    {
        int cleaned = 0;
        foreach (GameProfile g in GameCatalog.GetAllWithCustom(config.Data.CustomGames))
        {
            GameConfigData gc = config.Data.GetOrCreateGame(g.Id);
            if (!string.IsNullOrWhiteSpace(gc.ExePath) && IfeoRedirect.RemoveDangling(gc.ExePath))
                cleaned++;
        }
        Refresh();
        notify("清理完成", cleaned > 0 ? $"已清理 {cleaned} 条失效跳转键。" : "未发现指向不存在文件的失效键。", InfoBarSeverity.Success);
    }

    [RelayCommand]
    private void ExportDiagnostics()
    {
        try
        {
            string file = DiagnosticsService.Export(config);
            notify("诊断报告已生成", $"已保存至：{file}", InfoBarSeverity.Success);
        }
        catch (Exception ex)
        {
            notify("导出失败", ex.Message, InfoBarSeverity.Error);
        }
    }

    [RelayCommand]
    private void OpenLogFolder()
    {
        try
        {
            using Process? _ = Process.Start(new ProcessStartInfo("explorer.exe", config.BaseDir) { UseShellExecute = true });
        }
        catch { }
    }
}
