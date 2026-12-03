using System.Windows;
using Wpf.Ui.Controls;

namespace HOYORedirectX.App.Views;

public partial class FeatureGuideDialog : FluentWindow
{
    public FeatureGuideDialog()
    {
        InitializeComponent();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
