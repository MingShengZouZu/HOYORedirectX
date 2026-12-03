using System.IO;
using System.Windows;
using System.Windows.Controls;
using HOYORedirectX.Core.Games;
using Wpf.Ui.Controls;

namespace HOYORedirectX.App.Views;

public partial class CustomGameDialog : FluentWindow
{
    public CustomGameDefinition? ResultGame { get; private set; }
    public string ResultExePath { get; private set; } = "";

    public CustomGameDialog()
    {
        InitializeComponent();
    }

    private void OnBrowseClick(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择游戏主程序 (.exe)",
            Filter = "可执行文件 (*.exe)|*.exe",
            CheckFileExists = true
        };
        if (dlg.ShowDialog(this) == true)
        {
            ExePathBox.Text = dlg.FileName;
            if (string.IsNullOrWhiteSpace(NameBox.Text))
                NameBox.Text = Path.GetFileNameWithoutExtension(dlg.FileName);
        }
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        string exePath = ExePathBox.Text.Trim().Trim('"');
        string name = NameBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(exePath) || !exePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            System.Windows.MessageBox.Show(this, "请选择有效的 .exe 主程序。", "HOYORedirectX",
                System.Windows.MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (string.IsNullOrWhiteSpace(name))
            name = Path.GetFileNameWithoutExtension(exePath);

        string accent = (ColorCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "#4A90E2";
        string exeName = Path.GetFileName(exePath);

        ResultExePath = exePath;
        ResultGame = new CustomGameDefinition
        {
            Id = "custom_" + Guid.NewGuid().ToString("N")[..8],
            DisplayName = name,
            ExeName = exeName,
            AccentHex = accent
        };

        DialogResult = true;
        Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
