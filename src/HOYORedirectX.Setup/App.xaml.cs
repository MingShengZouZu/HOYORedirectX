using System.IO;
using System.Windows;
using HOYORedirectX.Core;
using Wpf.Ui.Appearance;

namespace HOYORedirectX.Setup;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        bool silent = e.Args.Any(a =>
            a.Equals("/S", StringComparison.OrdinalIgnoreCase) ||
            a.Equals("/SILENT", StringComparison.OrdinalIgnoreCase));

        if (silent)
        {
            string targetDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), AppInfo.FolderName);
            bool startMenu = true;
            bool desktop = true;

            foreach (string arg in e.Args)
            {
                if (arg.StartsWith("/DIR=", StringComparison.OrdinalIgnoreCase))
                    targetDir = arg[5..].Trim().Trim('"');
                else if (arg.Equals("/NOSTARTMENU", StringComparison.OrdinalIgnoreCase))
                    startMenu = false;
                else if (arg.Equals("/NODESKTOP", StringComparison.OrdinalIgnoreCase))
                    desktop = false;
            }

            try
            {
                InstallerEngine.Install(targetDir, startMenu, desktop, null);
                Shutdown(0);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Install failed: {ex.Message}");
                Shutdown(1);
            }
            return;
        }

        base.OnStartup(e);
        ApplicationThemeManager.Apply(
            SystemThemeManager.GetCachedSystemTheme() is SystemTheme.Light or SystemTheme.HCWhite
                ? ApplicationTheme.Light : ApplicationTheme.Dark,
            Wpf.Ui.Controls.WindowBackdropType.Mica,
            updateAccent: true);

        var win = new SetupWindow();
        MainWindow = win;
        win.Show();
    }
}
