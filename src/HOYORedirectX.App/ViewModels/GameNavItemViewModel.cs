using System.IO;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HOYORedirectX.App.Services;
using HOYORedirectX.Core.Games;
using HOYORedirectX.Core.Redirect;
using HOYORedirectX.Core.Runtime;

namespace HOYORedirectX.App.ViewModels;

public partial class GameNavItemViewModel : ObservableObject
{
    public GameProfile Profile { get; }
    public string Id => Profile.Id;
    public string DisplayName => Profile.DisplayName;
    public string ExeName => Profile.ExeName;
    public string AccentHex => Profile.AccentHex;
    public bool IsCustom => Profile.IsCustom;

    [ObservableProperty] private ImageSource? _iconSource;
    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private IfeoState _ifeoState = IfeoState.Disabled;
    [ObservableProperty] private bool _isConfigured;

    public string StatusBadgeText => IfeoState switch
    {
        IfeoState.EnabledByUs => "已接管",
        IfeoState.OwnedByOther => "外源占用",
        _ => IsConfigured ? "就绪" : "未配置"
    };

    public string StatusDotColor => IfeoState switch
    {
        IfeoState.EnabledByUs => "#3AA76D",
        IfeoState.OwnedByOther => "#D99B43",
        _ => IsConfigured ? "#8492A6" : "#5D6673"
    };

    partial void OnIfeoStateChanged(IfeoState value)
    {
        OnPropertyChanged(nameof(StatusBadgeText));
        OnPropertyChanged(nameof(StatusDotColor));
    }

    partial void OnIsConfiguredChanged(bool value)
    {
        OnPropertyChanged(nameof(StatusBadgeText));
        OnPropertyChanged(nameof(StatusDotColor));
    }

    public GameNavItemViewModel(GameProfile profile, string? exePath)
    {
        Profile = profile;
        IconSource = ExeIconLoader.LoadForGame(profile.IconAsset, exePath);
    }

    public void RefreshIcon(string? exePath)
    {
        IconSource = ExeIconLoader.LoadForGame(Profile.IconAsset, exePath);
    }
}

public partial class TargetItemViewModel : ObservableObject
{
    private readonly Action _onToggled;
    public TargetEntry Model { get; }

    [ObservableProperty] private string _path;
    [ObservableProperty] private string _args;
    [ObservableProperty] private TargetTiming _timing;
    [ObservableProperty] private int _delaySeconds;
    [ObservableProperty] private bool _enabled;
    [ObservableProperty] private bool _closeOnGameExit;
    [ObservableProperty] private TargetWindowStyle _windowStyle;
    [ObservableProperty] private bool _isBeingDragged;
    [ObservableProperty] private bool _isPathMissing;

    public string DisplayName => Model.Display;
    public bool IsLocalFileTarget => !string.IsNullOrWhiteSpace(Path) && !LaunchTarget.IsUri(Path);
    public bool HasCustomWindowStyle => WindowStyle != TargetWindowStyle.Normal;
    public string WindowStyleBadgeText => WindowStyle switch
    {
        TargetWindowStyle.Minimized => "最小化",
        TargetWindowStyle.Hidden => "隐藏",
        TargetWindowStyle.Stealth => "隐身",
        _ => ""
    };
    public string WindowStyleTooltip => LaunchTarget.DescribeWindowStyle(WindowStyle);

    public string TimingLabel => Timing switch
    {
        TargetTiming.AfterGame => DelaySeconds > 0 ? $"游戏后 +{DelaySeconds}s" : "游戏后",
        TargetTiming.OnGameExit => DelaySeconds > 0 ? $"退出后 +{DelaySeconds}s" : "退出收尾",
        _ => DelaySeconds > 0 ? $"游戏前 +{DelaySeconds}s" : "游戏前"
    };

    public string TimingColor => Timing switch
    {
        TargetTiming.AfterGame => "#7E6EE0",
        TargetTiming.OnGameExit => "#D9854C",
        _ => "#4F8EDB"
    };

    public string EnabledButtonText => Enabled ? "已启用" : "已停用";
    public string EnabledButtonBackground => Enabled ? "#243AA76D" : "#1A8492A6";
    public string EnabledButtonBorder => Enabled ? "#703AA76D" : "#4A8492A6";
    public string EnabledButtonForeground => Enabled ? "#3AA76D" : "#8492A6";
    public double RowOpacity => IsBeingDragged ? 0.22 : (Enabled ? 1.0 : 0.62);

    public bool HasArgs => !string.IsNullOrWhiteSpace(Args);

    public TargetItemViewModel(TargetEntry model, Action onToggled)
    {
        Model = model;
        _onToggled = onToggled;
        _path = model.Path;
        _args = model.Args;
        _timing = model.EffectiveTiming;
        _delaySeconds = model.DelaySeconds;
        _enabled = model.Enabled;
        _closeOnGameExit = model.CloseOnGameExit;
        _windowStyle = model.WindowStyle;
        RefreshFileHealth();
    }

    public void RefreshFileHealth()
    {
        if (string.IsNullOrWhiteSpace(Path) || LaunchTarget.IsUri(Path))
        {
            IsPathMissing = false;
            return;
        }
        try
        {
            string trimmed = Path.Trim().Trim('"');
            IsPathMissing = !File.Exists(trimmed);
        }
        catch
        {
            IsPathMissing = true;
        }
    }

    [RelayCommand]
    private void ToggleEnabled() => Enabled = !Enabled;

    partial void OnEnabledChanged(bool value)
    {
        Model.Enabled = value;
        OnPropertyChanged(nameof(EnabledButtonText));
        OnPropertyChanged(nameof(EnabledButtonBackground));
        OnPropertyChanged(nameof(EnabledButtonBorder));
        OnPropertyChanged(nameof(EnabledButtonForeground));
        OnPropertyChanged(nameof(RowOpacity));
        _onToggled();
    }

    partial void OnIsBeingDraggedChanged(bool value)
    {
        OnPropertyChanged(nameof(RowOpacity));
    }

    public void RefreshFromModel()
    {
        Path = Model.Path;
        Args = Model.Args;
        Timing = Model.EffectiveTiming;
        DelaySeconds = Model.DelaySeconds;
        CloseOnGameExit = Model.CloseOnGameExit;
        WindowStyle = Model.WindowStyle;
        if (Enabled != Model.Enabled)
            Enabled = Model.Enabled;
        RefreshFileHealth();
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(IsLocalFileTarget));
        OnPropertyChanged(nameof(HasCustomWindowStyle));
        OnPropertyChanged(nameof(WindowStyleBadgeText));
        OnPropertyChanged(nameof(WindowStyleTooltip));
        OnPropertyChanged(nameof(TimingLabel));
        OnPropertyChanged(nameof(TimingColor));
        OnPropertyChanged(nameof(HasArgs));
        OnPropertyChanged(nameof(RowOpacity));
    }
}

public sealed class LaunchHistoryItemViewModel(LaunchHistoryRecord rec)
{
    public string TimeText => new DateTime(rec.TimestampUtcTicks, DateTimeKind.Utc).ToLocalTime().ToString("MM-dd HH:mm:ss");
    public string GameName => rec.GameName;
    public string ProfileName => string.IsNullOrEmpty(rec.ProfileName) ? "默认预设" : rec.ProfileName;
    public string Route => rec.Route;
    public string ParentProcess => rec.ParentProcess;
    public string Summary => rec.Summary;
    public string DurationText => rec.DurationMs >= 1000 ? $"{rec.DurationMs / 1000.0:F1}s" : $"{rec.DurationMs}ms";
    public string StatusColor => rec.Succeeded ? "#2ECC71" : "#E74C3C";
    public string StatusLabel => rec.Succeeded ? "成功" : "异常";
}
