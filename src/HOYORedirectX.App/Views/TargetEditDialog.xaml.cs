using System.Windows;
using System.Windows.Controls;
using HOYORedirectX.Core.Games;
using Wpf.Ui.Controls;

namespace HOYORedirectX.App.Views;

public partial class TargetEditDialog : FluentWindow
{
    private readonly TargetEntry _target;

    public TargetEditDialog(TargetEntry target, bool isNew)
    {
        InitializeComponent();
        _target = target;
        Title = isNew ? "添加启动目标" : "编辑启动目标";
        TitleBar.Title = Title;

        PathBox.Text = target.Path;
        ArgsBox.Text = target.Args;
        TimingCombo.SelectedIndex = target.EffectiveTiming == TargetTiming.AfterGame ? 1 : 0;
        WindowStyleCombo.SelectedIndex = target.WindowStyle switch
        {
            TargetWindowStyle.Minimized => 1,
            TargetWindowStyle.Hidden => 2,
            _ => 0
        };
        DelayBox.Value = target.DelaySeconds;
        CloseOnExitSwitch.IsChecked = target.CloseOnGameExit;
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

        string tag = (TimingCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "BeforeGame";
        string winTag = (WindowStyleCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "Normal";
        _target.Path = path;
        _target.Args = ArgsBox.Text.Trim();
        _target.EffectiveTiming = tag == "AfterGame" ? TargetTiming.AfterGame : TargetTiming.BeforeGame;
        _target.WindowStyle = winTag switch
        {
            "Minimized" => TargetWindowStyle.Minimized,
            "Hidden" => TargetWindowStyle.Hidden,
            _ => TargetWindowStyle.Normal
        };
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
