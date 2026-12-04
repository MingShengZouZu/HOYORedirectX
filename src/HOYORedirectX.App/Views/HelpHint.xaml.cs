using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace HOYORedirectX.App.Views;

public partial class HelpHint : System.Windows.Controls.UserControl
{
    private static readonly CubicEase EaseOut = new() { EasingMode = EasingMode.EaseOut };

    private readonly DispatcherTimer _openTimer;
    private readonly DispatcherTimer _closeTimer;
    private Window? _hostWindow;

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

        _openTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(90) };
        _openTimer.Tick += (_, _) =>
        {
            _openTimer.Stop();
            OpenAnimated();
        };

        _closeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(140) };
        _closeTimer.Tick += (_, _) =>
        {
            _closeTimer.Stop();
            if (!HintButton.IsMouseOver && !PopupCard.IsMouseOver)
                CloseAnimated();
        };

        Loaded += (_, _) =>
        {
            _hostWindow = Window.GetWindow(this);
            if (_hostWindow is not null)
            {
                _hostWindow.Deactivated += OnHostWindowDismiss;
                _hostWindow.LocationChanged += OnHostWindowDismiss;
            }
        };

        Unloaded += (_, _) =>
        {
            if (_hostWindow is not null)
            {
                _hostWindow.Deactivated -= OnHostWindowDismiss;
                _hostWindow.LocationChanged -= OnHostWindowDismiss;
                _hostWindow = null;
            }
            _openTimer.Stop();
            _closeTimer.Stop();
            HintPopup.IsOpen = false;
        };
    }

    private void OnHostWindowDismiss(object? sender, EventArgs e)
    {
        _openTimer.Stop();
        _closeTimer.Stop();
        HintPopup.IsOpen = false;
    }

    private void OnHoverEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _closeTimer.Stop();
        if (HintPopup.IsOpen)
        {
            OpenAnimated();
            return;
        }
        _openTimer.Stop();
        _openTimer.Start();
    }

    private void OnHoverLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _openTimer.Stop();
        _closeTimer.Stop();
        _closeTimer.Start();
    }

    private void OnHintClick(object sender, RoutedEventArgs e)
    {
        _openTimer.Stop();
        _closeTimer.Stop();
        if (HintPopup.IsOpen) CloseAnimated();
        else OpenAnimated();
    }

    private void OpenAnimated()
    {
        if (!HintPopup.IsOpen)
        {
            PopupCard.Opacity = 0;
            PopupScale.ScaleX = 0.94;
            PopupScale.ScaleY = 0.94;
            PopupSlide.Y = -6;
            HintPopup.IsOpen = true;
        }

        var dur = TimeSpan.FromMilliseconds(160);
        PopupCard.BeginAnimation(OpacityProperty, new DoubleAnimation(1, dur) { EasingFunction = EaseOut });
        PopupScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, dur) { EasingFunction = EaseOut });
        PopupScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, dur) { EasingFunction = EaseOut });
        PopupSlide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, dur) { EasingFunction = EaseOut });
    }

    private void CloseAnimated()
    {
        if (!HintPopup.IsOpen) return;
        var dur = TimeSpan.FromMilliseconds(110);
        var fade = new DoubleAnimation(0, dur) { EasingFunction = EaseOut };
        fade.Completed += (_, _) =>
        {
            if (!HintButton.IsMouseOver && !PopupCard.IsMouseOver)
                HintPopup.IsOpen = false;
        };
        PopupCard.BeginAnimation(OpacityProperty, fade);
        PopupScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.96, dur) { EasingFunction = EaseOut });
        PopupScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.96, dur) { EasingFunction = EaseOut });
        PopupSlide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-4, dur) { EasingFunction = EaseOut });
    }
}
