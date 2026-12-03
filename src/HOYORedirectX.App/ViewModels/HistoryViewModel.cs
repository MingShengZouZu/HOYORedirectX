using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HOYORedirectX.App.Services;
using HOYORedirectX.Core.Config;
using HOYORedirectX.Core.Runtime;
using Wpf.Ui.Controls;

namespace HOYORedirectX.App.ViewModels;

public partial class HistoryViewModel(ConfigService config, IDialogService dialogs, Action<string, string, InfoBarSeverity> notify) : ObservableObject
{
    public ObservableCollection<LaunchHistoryItemViewModel> Items { get; } = [];

    [RelayCommand]
    public void Refresh()
    {
        Items.Clear();
        foreach (LaunchHistoryRecord rec in LaunchHistoryStore.Load(config.BaseDir))
            Items.Add(new LaunchHistoryItemViewModel(rec));
    }

    [RelayCommand]
    private void Clear()
    {
        if (Items.Count == 0) return;
        if (!dialogs.Confirm("清空启动历史", "确定要清空全部启动历史记录吗？"))
            return;
        LaunchHistoryStore.Clear(config.BaseDir);
        Items.Clear();
        notify("已清空", "启动历史记录已清除。", InfoBarSeverity.Informational);
    }
}
