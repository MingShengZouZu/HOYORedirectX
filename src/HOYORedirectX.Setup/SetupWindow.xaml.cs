using System.Diagnostics;
using System.IO;
using System.Windows;
using HOYORedirectX.Core;
using Microsoft.Win32;
using Wpf.Ui.Controls;

namespace HOYORedirectX.Setup;

public partial class SetupWindow : FluentWindow
{
    public SetupWindow()
    {
        InitializeComponent();
        HeaderText.Text = $"安装 {AppInfo.ProductName} v{AppInfo.Version}";
        DirBox.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), AppInfo.FolderName);
    }

    private void SetBusy(bool busy)
    {
        InstallBtn.IsEnabled = !busy;
        CancelBtn.IsEnabled = !busy;
        BrowseBtn.IsEnabled = !busy;
        DirBox.IsEnabled = !busy;
        StartMenuCheck.IsEnabled = !busy;
        DesktopCheck.IsEnabled = !busy;
        Progress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnBrowseClick(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "选择安装目录" };
        if (dlg.ShowDialog(this) == true)
        {
            string picked = dlg.FolderName.TrimEnd('\\');
            if (!picked.EndsWith(AppInfo.FolderName, StringComparison.OrdinalIgnoreCase))
                picked = Path.Combine(picked, AppInfo.FolderName);
            DirBox.Text = picked;
        }
    }

    private async void OnInstallClick(object sender, RoutedEventArgs e)
    {
        string targetDir = DirBox.Text.Trim();
        // Validate BEFORE disabling controls (fixes v1.x UI deadlock bug)
        try
        {
            InstallerEngine.ValidateTargetDirectory(targetDir);
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(this, ex.Message, AppInfo.ProductName,
                System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
            return;
        }

        bool startMenu = StartMenuCheck.IsChecked == true;
        bool desktop = DesktopCheck.IsChecked == true;
        SetBusy(true);

        try
        {
            await Task.Run(() => InstallerEngine.Install(targetDir, startMenu, desktop, (pct, msg) =>
            {
                Dispatcher.Invoke(() =>
                {
                    Progress.Value = pct;
                    StatusText.Text = msg;
                });
            }));

            var res = System.Windows.MessageBox.Show(
                this, "安装完成！是否立即启动 HOYORedirectX？", AppInfo.ProductName,
                System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Information);
            if (res == System.Windows.MessageBoxResult.Yes)
            {
                string exe = Path.Combine(targetDir, AppInfo.AppExe);
                if (File.Exists(exe))
                    using (Process? _ = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true })) { }
            }
            Close();
        }
        catch (Exception ex)
        {
            SetBusy(false);
            StatusText.Text = "";
            System.Windows.MessageBox.Show(this, $"安装失败：\n{ex.Message}", AppInfo.ProductName,
                System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
        }
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => Close();
}
