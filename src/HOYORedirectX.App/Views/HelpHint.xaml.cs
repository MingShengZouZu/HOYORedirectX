using System.Windows;

namespace HOYORedirectX.App.Views;

public partial class HelpHint : System.Windows.Controls.UserControl
{
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(HelpHint), new PropertyMetadata(""));

    public static readonly DependencyProperty DescriptionProperty = DependencyProperty.Register(
        nameof(Description), typeof(string), typeof(HelpHint), new PropertyMetadata(""));

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string Description
    {
        get => (string)GetValue(DescriptionProperty);
        set => SetValue(DescriptionProperty, value);
    }

    public HelpHint()
    {
        InitializeComponent();
    }

    private void OnHintClick(object sender, RoutedEventArgs e)
    {
        HintPopup.IsOpen = !HintPopup.IsOpen;
    }
}
