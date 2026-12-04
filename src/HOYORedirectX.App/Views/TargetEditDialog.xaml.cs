using System.Windows;
using System.Windows.Controls;
using HOYORedirectX.Core.Games;
using Wpf.Ui.Controls;

namespace HOYORedirectX.App.Views;

public partial class TargetEditDialog : FluentWindow
{
    private readonly TargetEntry _target;
    private readonly bool _isNew;
    private bool _userChangedWindowStyle;
    private bool _suppressComboEvents;

    public TargetEditDialog(TargetEntry target, bool isNew)
    {
        InitializeComponent();
        _target = target;
        _isNew = isNew;
        Title = isNew ? "添加启动目标" : "编辑启动目标";
        TitleBar.Title = Title;

        _suppressComboEvents = true;
        PathBox.Text = target.Path;
        ArgsBox.Text = target.Args;
        TimingCombo.SelectedIndex = target.EffectiveTiming switch
        {
            TargetTiming.AfterGame => 1,
            TargetTiming.OnGameExit => 2,
            _ => 0
        };
        SetSelectedWindowStyle(target.WindowStyle);
        DelayBox.Value = target.DelaySeconds;
        CloseOnExitSwitch.IsChecked = target.CloseOnGameExit;
        _suppressComboEvents = false;

        UpdateWindowStyleDescription();
        if (_isNew && !string.IsNullOrWhiteSpace(target.Path))
            ApplyAutoRecommendation(target.Path, autoSelect: true);
    }

    private TargetWindowStyle GetSelectedWindowStyle()
    {
        string winTag = (WindowStyleCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "Normal";
        return winTag switch
        {
            "Minimized" => TargetWindowStyle.Minimized,
            "Hidden" => TargetWindowStyle.Hidden,
            "Stealth" => TargetWindowStyle.Stealth,
            _ => TargetWindowStyle.Normal
        };
    }

    private void SetSelectedWindowStyle(TargetWindowStyle style)
    {
        WindowStyleCombo.SelectedIndex = style switch
        {
            TargetWindowStyle.Minimized => 1,
            TargetWindowStyle.Hidden => 2,
            TargetWindowStyle.Stealth => 3,
            _ => 0
        };
    }

    private TargetTiming GetSelectedTiming()
    {
        string tag = (TimingCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "BeforeGame";
        return tag switch
        {
            "AfterGame" => TargetTiming.AfterGame,
            "OnGameExit" => TargetTiming.OnGameExit,
            _ => TargetTiming.BeforeGame
        };
    }

    private void UpdateWindowStyleDescription()
    {
        if (WindowStyleDescText is null) return;
        TargetWindowStyle style = GetSelectedWindowStyle();
        WindowStyleDescText.Text = LaunchTarget.DescribeWindowStyle(style);

        if (AutoRecommendText is null) return;
        if (style == TargetWindowStyle.Stealth && GetSelectedTiming() != TargetTiming.BeforeGame)
        {
            AutoRecommendText.Text = "提示：「隐身启动（进托盘）」仅对「游戏前启动」生效；其他时机建议改用「最小化启动」或「隐藏窗口」。";
            AutoRecommendText.Visibility = Visibility.Visible;
        }
        else if (AutoRecommendText.Text.StartsWith("提示：", StringComparison.Ordinal))
        {
            AutoRecommendText.Text = "";
            AutoRecommendText.Visibility = Visibility.Collapsed;
        }
    }

    private void ApplyAutoRecommendation(string path, bool autoSelect)
    {
        WindowStyleRecommendation rec = LaunchTarget.RecommendWindowStyle(path);
        if (autoSelect)
        {
            _suppressComboEvents = true;
            SetSelectedWindowStyle(rec.Style);
            _suppressComboEvents = false;
        }

        UpdateWindowStyleDescription();
        if (GetSelectedWindowStyle() == TargetWindowStyle.Stealth && GetSelectedTiming() == TargetTiming.AfterGame)
            return;

        if (autoSelect)
        {
            if (!string.IsNullOrWhiteSpace(rec.Reason))
            {
                AutoRecommendText.Text = "自动识别：" + rec.Reason;
                AutoRecommendText.Visibility = Visibility.Visible;
            }
            else
            {
                AutoRecommendText.Text = "";
                AutoRecommendText.Visibility = Visibility.Collapsed;
            }
        }
        else if (rec.Style != GetSelectedWindowStyle() && !string.IsNullOrWhiteSpace(rec.Reason))
        {
            AutoRecommendText.Text = "建议：" + rec.Reason;
            AutoRecommendText.Visibility = Visibility.Visible;
        }
        else if (AutoRecommendText.Text.StartsWith("建议：", StringComparison.Ordinal))
        {
            AutoRecommendText.Text = "";
            AutoRecommendText.Visibility = Visibility.Collapsed;
        }
    }

    private void OnPathTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressComboEvents) return;
        bool autoSelect = _isNew && !_userChangedWindowStyle;
        ApplyAutoRecommendation(PathBox.Text, autoSelect);
    }

    private void OnTimingChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressComboEvents) return;
        UpdateWindowStyleDescription();
    }

    private void OnWindowStyleChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateWindowStyleDescription();
        if (_suppressComboEvents) return;
        _userChangedWindowStyle = true;
        if (AutoRecommendText is not null && !AutoRecommendText.Text.StartsWith("提示：", StringComparison.Ordinal))
            AutoRecommendText.Visibility = Visibility.Collapsed;
    }

    private void OnBrowseClick(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择启动目标程序或脚本",
            Filter = "可执行文件与脚本 (*.exe;*.bat;*.cmd;*.lnk;*.ps1)|*.exe;*.bat;*.cmd;*.lnk;*.ps1|所有文件 (*.*)|*.*",
            CheckFileExists = true
        };
        if (dlg.ShowDialog(this) == true)
            PathBox.Text = dlg.FileName;
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        string path = PathBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(path))
        {
            System.Windows.MessageBox.Show(this, "请填写目标路径或协议 URI。", "HOYORedirectX",
                System.Windows.MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _target.Path = path;
        _target.Args = ArgsBox.Text.Trim();
        _target.EffectiveTiming = GetSelectedTiming();
        _target.WindowStyle = GetSelectedWindowStyle();
        _target.DelaySeconds = Math.Clamp((int)(DelayBox.Value ?? 0), 0, 120);
        _target.CloseOnGameExit = CloseOnExitSwitch.IsChecked == true;
        DialogResult = true;
        Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
