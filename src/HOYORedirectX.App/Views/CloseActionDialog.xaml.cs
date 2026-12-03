using System.Windows;
using Wpf.Ui.Controls;

namespace HOYORedirectX.App.Views;

public partial class CloseActionDialog : FluentWindow
{
    public string SelectedAction { get; private set; } = "tray"; // "tray" | "exit"
    public bool RememberChoice { get; private set; }

    public CloseActionDialog()
    {
        InitializeComponent();
    }

    private void OnConfirmClick(object sender, RoutedEventArgs e)
    {
        SelectedAction = RadioExit.IsChecked == true ? "exit" : "tray";
        RememberChoice = RememberCheck.IsChecked == true;
        DialogResult = true;
        Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
