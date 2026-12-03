using System.Windows;
using System.Windows.Input;
using Wpf.Ui.Controls;

namespace HOYORedirectX.App.Views;

public partial class PromptDialog : FluentWindow
{
    public string ResultText { get; private set; } = "";

    public PromptDialog(string title, string label, string initialValue)
    {
        InitializeComponent();
        Title = title;
        TitleBar.Title = title;
        LabelText.Text = label;
        InputBox.Text = initialValue;

        Loaded += (_, _) =>
        {
            InputBox.Focus();
            InputBox.SelectAll();
        };
    }

    private void OnInputKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            Accept();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            DialogResult = false;
            Close();
            e.Handled = true;
        }
    }

    private void OnOkClick(object sender, RoutedEventArgs e) => Accept();

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void Accept()
    {
        string trimmed = InputBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(trimmed)) return;
        ResultText = trimmed;
        DialogResult = true;
        Close();
    }
}
