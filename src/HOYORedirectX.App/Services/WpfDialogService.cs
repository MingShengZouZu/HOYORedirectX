using HOYORedirectX.App.Views;
using HOYORedirectX.Core.Games;

namespace HOYORedirectX.App.Services;

public sealed class WpfDialogService : IDialogService
{
    public string? PickOpenFile(string title, string filter)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = title,
            Filter = filter,
            CheckFileExists = true
        };
        return dlg.ShowDialog() == true ? dlg.FileName : null;
    }

    public string? PickSaveFile(string title, string filter, string defaultFileName)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = title,
            Filter = filter,
            FileName = defaultFileName
        };
        return dlg.ShowDialog() == true ? dlg.FileName : null;
    }

    public string? PickFolder(string title)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = title };
        return dlg.ShowDialog() == true ? dlg.FolderName : null;
    }

    public bool ShowTargetEditor(TargetEntry entry, bool isNew)
    {
        var dlg = new TargetEditDialog(entry, isNew)
        {
            Owner = System.Windows.Application.Current?.MainWindow
        };
        return dlg.ShowDialog() == true;
    }

    public (CustomGameDefinition Game, string ExePath)? ShowAddCustomGame()
    {
        var dlg = new CustomGameDialog
        {
            Owner = System.Windows.Application.Current?.MainWindow
        };
        return dlg.ShowDialog() == true && dlg.ResultGame is not null
            ? (dlg.ResultGame, dlg.ResultExePath)
            : null;
    }

    public string? PromptText(string title, string label, string initialValue)
    {
        var dlg = new PromptDialog(title, label, initialValue)
        {
            Owner = System.Windows.Application.Current?.MainWindow
        };
        return dlg.ShowDialog() == true ? dlg.ResultText : null;
    }

    public bool Confirm(string title, string message)
    {
        System.Windows.Window? owner = System.Windows.Application.Current?.MainWindow;
        System.Windows.MessageBoxResult res = owner is not null
            ? System.Windows.MessageBox.Show(owner, message, title, System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Question)
            : System.Windows.MessageBox.Show(message, title, System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Question);
        return res == System.Windows.MessageBoxResult.Yes;
    }
}
