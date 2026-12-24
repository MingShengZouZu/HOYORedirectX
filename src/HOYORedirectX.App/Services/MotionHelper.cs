using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace HOYORedirectX.App.Services;

/// <summary>
/// Centralized, GPU-composited motion choreography for windows, dropdowns, buttons, and cards.
/// Uses FillBehavior.Stop with clean base values so no element can ever get stuck invisible or scaled.
/// </summary>
public static class MotionHelper
{
    public static readonly CubicEase CubicOut = new() { EasingMode = EasingMode.EaseOut };
    public static readonly PowerEase SmoothOut = new() { EasingMode = EasingMode.EaseOut, Power = 2.4 };
    public static readonly PowerEase QuarticOut = new() { EasingMode = EasingMode.EaseOut, Power = 3.2 };
    public static readonly BackEase SoftBackOut = new() { EasingMode = EasingMode.EaseOut, Amplitude = 0.24 };
    public static readonly SineEase SineInOut = new() { EasingMode = EasingMode.EaseInOut };

    private static bool _installed;

    public static bool IsMotionEnabled => SystemParameters.ClientAreaAnimation;

    public static void InstallGlobalBehaviors()
    {
        if (_installed) return;
        _installed = true;

        EventManager.RegisterClassHandler(
            typeof(Window),
            FrameworkElement.LoadedEvent,
            new RoutedEventHandler(OnAnyWindowLoaded));

        EventManager.RegisterClassHandler(
            typeof(System.Windows.Controls.ComboBox),
            FrameworkElement.LoadedEvent,
            new RoutedEventHandler(OnComboBoxLoaded));

        EventManager.RegisterClassHandler(
            typeof(Wpf.Ui.Controls.Button),
            UIElement.PreviewMouseLeftButtonDownEvent,
            new MouseButtonEventHandler(OnButtonPressDown),
            handledEventsToo: true);

        EventManager.RegisterClassHandler(
            typeof(Wpf.Ui.Controls.Button),
            UIElement.PreviewMouseLeftButtonUpEvent,
            new MouseButtonEventHandler(OnButtonPressUp),
            handledEventsToo: true);

        EventManager.RegisterClassHandler(
            typeof(Wpf.Ui.Controls.Button),
            UIElement.MouseLeaveEvent,
            new System.Windows.Input.MouseEventHandler(OnButtonMouseLeave),
            handledEventsToo: true);

        EventManager.RegisterClassHandler(
            typeof(Wpf.Ui.Controls.Button),
            UIElement.LostMouseCaptureEvent,
            new System.Windows.Input.MouseEventHandler(OnButtonLostCapture),
            handledEventsToo: true);
    }

    private static void OnAnyWindowLoaded(object sender, RoutedEventArgs e)
    {
        if (!IsMotionEnabled || sender is not Window win) return;
        if (win.Content is not FrameworkElement root) return;

        bool isMain = win is Views.MainWindow;
        double fromScale = isMain ? 0.975 : 0.945;
        double fromY = isMain ? 10 : 12;
        int durMs = 230;

        PlayWindowPopIn(root, fromScale, fromY, durMs);
    }

    public static void PlayWindowPopIn(FrameworkElement root, double fromScale = 0.95, double fromY = 12, int durationMs = 230)
    {
        if (!IsMotionEnabled) return;

        (ScaleTransform scale, TranslateTransform translate) = EnsureScaleAndTranslate(root, new System.Windows.Point(0.5, 0.45));
        // Keep clean base values so FillBehavior.Stop always returns to 1.0 / 0.0 and releases animation clocks
        root.Opacity = 1.0;
        scale.ScaleX = 1.0;
        scale.ScaleY = 1.0;
        translate.Y = 0.0;

        var dur = TimeSpan.FromMilliseconds(durationMs);

        root.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(durationMs * 0.78))
        {
            EasingFunction = CubicOut,
            FillBehavior = FillBehavior.Stop
        });
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(fromScale, 1.0, dur)
        {
            EasingFunction = SmoothOut,
            FillBehavior = FillBehavior.Stop
        });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(fromScale, 1.0, dur)
        {
            EasingFunction = SmoothOut,
            FillBehavior = FillBehavior.Stop
        });
        translate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(fromY, 0.0, dur)
        {
            EasingFunction = SmoothOut,
            FillBehavior = FillBehavior.Stop
        });
    }

    private static void OnComboBoxLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.ComboBox combo) return;
        combo.DropDownOpened -= OnComboBoxDropDownOpened;
        combo.DropDownOpened += OnComboBoxDropDownOpened;
    }

    private static void OnComboBoxDropDownOpened(object? sender, EventArgs e)
    {
        if (!IsMotionEnabled || sender is not System.Windows.Controls.ComboBox combo) return;

        // Never alter Popup.PopupAnimation while open or replace Popup.Child.RenderTransform
        // (WPF-UI's ComboBox template owns the popup's native layout & slide).
        // Apply only a safe, non-blocking Opacity fade with FillBehavior.Stop so the dropdown
        // can NEVER get stuck invisible in modal dialogs.
        Popup? popup = combo.Template?.FindName("PART_Popup", combo) as Popup
            ?? combo.Template?.FindName("Popup", combo) as Popup
            ?? FindVisualChild<Popup>(combo);

        if (popup?.Child is not FrameworkElement content) return;

        content.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.35, 1.0, TimeSpan.FromMilliseconds(140))
        {
            EasingFunction = CubicOut,
            FillBehavior = FillBehavior.Stop
        });
    }

    private static void OnButtonPressDown(object sender, MouseButtonEventArgs e)
    {
        if (!IsMotionEnabled || sender is not FrameworkElement btn || !btn.IsEnabled) return;
        if (btn.ActualWidth < 44) return;

        (ScaleTransform scale, _) = EnsureScaleAndTranslate(btn, new System.Windows.Point(0.5, 0.5));
        var dur = TimeSpan.FromMilliseconds(70);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.98, dur) { EasingFunction = CubicOut });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.98, dur) { EasingFunction = CubicOut });
    }

    private static void OnButtonPressUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement btn)
            RestoreButtonScale(btn);
    }

    private static void OnButtonMouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (sender is FrameworkElement btn)
            RestoreButtonScale(btn);
    }

    private static void OnButtonLostCapture(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (sender is FrameworkElement btn)
            RestoreButtonScale(btn);
    }

    private static void RestoreButtonScale(FrameworkElement btn)
    {
        if (btn.RenderTransform is not TransformGroup tg) return;
        ScaleTransform? scale = tg.Children.OfType<ScaleTransform>().FirstOrDefault();
        if (scale is null) return;
        var dur = TimeSpan.FromMilliseconds(120);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.0, dur) { EasingFunction = CubicOut, FillBehavior = FillBehavior.Stop });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.0, dur) { EasingFunction = CubicOut, FillBehavior = FillBehavior.Stop });
    }

    public static void PlayStaggeredEntrance(FrameworkElement element, int delayMs = 0, double fromY = 14, int durationMs = 260)
    {
        if (!IsMotionEnabled) return;

        // Pure TranslateTransform + Opacity (no ScaleTransform) avoids per-frame ClearType glyph re-rasterization
        (_, TranslateTransform translate) = EnsureScaleAndTranslate(element, new System.Windows.Point(0.5, 0.5));
        element.Opacity = 1.0;
        translate.Y = 0.0;

        TimeSpan tDelay = TimeSpan.FromMilliseconds(delayMs);
        TimeSpan tEndOp = TimeSpan.FromMilliseconds(delayMs + durationMs * 0.72);
        TimeSpan tEndY = TimeSpan.FromMilliseconds(delayMs + durationMs);

        var op = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        op.KeyFrames.Add(new DiscreteDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        if (delayMs > 0)
            op.KeyFrames.Add(new DiscreteDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(tDelay)));
        op.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(tEndOp), CubicOut));

        var y = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        y.KeyFrames.Add(new DiscreteDoubleKeyFrame(fromY, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        if (delayMs > 0)
            y.KeyFrames.Add(new DiscreteDoubleKeyFrame(fromY, KeyTime.FromTimeSpan(tDelay)));
        y.KeyFrames.Add(new EasingDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(tEndY), QuarticOut));

        element.BeginAnimation(UIElement.OpacityProperty, op);
        translate.BeginAnimation(TranslateTransform.YProperty, y);
    }

    public static void PlayPop(FrameworkElement element, double peakScale = 1.07, int durationMs = 240)
    {
        if (!IsMotionEnabled) return;

        (ScaleTransform scale, _) = EnsureScaleAndTranslate(element, new System.Windows.Point(0.5, 0.5));
        scale.ScaleX = 1.0;
        scale.ScaleY = 1.0;

        var kx = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        kx.KeyFrames.Add(new EasingDoubleKeyFrame(peakScale, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(durationMs * 0.36)), CubicOut));
        kx.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(durationMs)), SoftBackOut));

        var ky = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        ky.KeyFrames.Add(new EasingDoubleKeyFrame(peakScale, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(durationMs * 0.36)), CubicOut));
        ky.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(durationMs)), SoftBackOut));

        scale.BeginAnimation(ScaleTransform.ScaleXProperty, kx);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, ky);
    }

    public static void PlaySheenSweep(FrameworkElement sheenElement, TranslateTransform sheenTranslate, double containerWidth, int delayMs = 150)
    {
        if (!IsMotionEnabled || containerWidth <= 0) return;

        sheenTranslate.BeginAnimation(TranslateTransform.XProperty, null);
        sheenElement.BeginAnimation(UIElement.OpacityProperty, null);

        double startX = -260;
        double endX = containerWidth + 260;
        var dur = TimeSpan.FromMilliseconds(680);
        TimeSpan? begin = delayMs > 0 ? TimeSpan.FromMilliseconds(delayMs) : null;

        sheenTranslate.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(startX, endX, dur)
        {
            BeginTime = begin,
            EasingFunction = SineInOut,
            FillBehavior = FillBehavior.Stop
        });

        var op = new DoubleAnimationUsingKeyFrames { BeginTime = begin, FillBehavior = FillBehavior.Stop };
        op.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        op.KeyFrames.Add(new EasingDoubleKeyFrame(0.62, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(200)), SineInOut));
        op.KeyFrames.Add(new EasingDoubleKeyFrame(0.62, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(460)), SineInOut));
        op.KeyFrames.Add(new EasingDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(dur), SineInOut));
        sheenElement.BeginAnimation(UIElement.OpacityProperty, op);
    }

    public static (ScaleTransform Scale, TranslateTransform Translate) EnsureScaleAndTranslate(
        FrameworkElement element, System.Windows.Point origin)
    {
        element.RenderTransformOrigin = origin;

        if (element.RenderTransform is TransformGroup existing)
        {
            ScaleTransform? s = existing.Children.OfType<ScaleTransform>().FirstOrDefault();
            TranslateTransform? t = existing.Children.OfType<TranslateTransform>().FirstOrDefault();
            if (s is null)
            {
                s = new ScaleTransform(1, 1);
                existing.Children.Insert(0, s);
            }
            if (t is null)
            {
                t = new TranslateTransform(0, 0);
                existing.Children.Add(t);
            }
            return (s, t);
        }

        var group = new TransformGroup();
        var scale = new ScaleTransform(1, 1);
        var translate = element.RenderTransform as TranslateTransform ?? new TranslateTransform(0, 0);
        group.Children.Add(scale);
        group.Children.Add(translate);
        element.RenderTransform = group;
        return (scale, translate);
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, i);
            if (child is T typed) return typed;
            T? nested = FindVisualChild<T>(child);
            if (nested is not null) return nested;
        }
        return null;
    }
}
