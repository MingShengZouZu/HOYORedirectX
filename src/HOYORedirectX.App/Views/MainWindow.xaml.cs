using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using HOYORedirectX.App.Services;
using HOYORedirectX.App.ViewModels;
using HOYORedirectX.Core.Games;
using Wpf.Ui.Controls;

namespace HOYORedirectX.App.Views;

public partial class MainWindow : FluentWindow
{
    private readonly MainViewModel _vm;
    private readonly TrayService _tray;
    private static readonly CubicEase EaseOut = new() { EasingMode = EasingMode.EaseOut };

    // Live drag-and-reorder state (floating ghost card + real-time squeeze animation)
    private System.Windows.Point _dragStartWindowPos;
    private System.Windows.Point _dragPointerOffset;
    private TargetItemViewModel? _dragCandidate;
    private Border? _dragSourceCard;
    private Border? _dragGhostCard;
    private bool _isDraggingTarget;
    private bool _dragOrderChanged;
    private bool _isExplicitExit;
    private long _lastGameSwitchTickMs;
    private long _lastSheenTickMs;

    public MainWindow(MainViewModel vm, TrayService tray)
    {
        InitializeComponent();
        _vm = vm;
        _tray = tray;
        DataContext = vm;

        _vm.PropertyChanged += OnViewModelPropertyChanged;

        PreviewMouseMove += OnWindowPreviewMouseMove;
        PreviewMouseLeftButtonUp += OnWindowPreviewMouseLeftButtonUp;
        LostMouseCapture += OnWindowLostMouseCapture;
        PreviewKeyDown += OnWindowPreviewKeyDown;

        _tray.ShowRequested += () => Dispatcher.Invoke(RestoreFromTrayOrMinimized);
        _tray.LaunchCurrentRequested += () => Dispatcher.Invoke(() => _vm.LaunchCurrentGameCommand.Execute(null));
        _tray.ToggleRedirectRequested += () => Dispatcher.Invoke(() => _vm.ToggleRedirectCommand.Execute(null));
        _tray.SelectGameRequested += id => Dispatcher.Invoke(() => _vm.SelectGameById(id));
        _tray.SelectProfileRequested += id => Dispatcher.Invoke(() => _vm.SelectProfileById(id));
        _tray.ExitRequested += () => Dispatcher.Invoke(() =>
        {
            _isExplicitExit = true;
            _tray.Dispose();
            System.Windows.Application.Current.Shutdown();
        });

        Closing += OnWindowClosing;

        StateChanged += (_, _) =>
        {
            bool minimized = WindowState == WindowState.Minimized;
            _vm.SetWindowMinimized(minimized);
            if (minimized)
            {
                StopAmbientAuroraBreath();
                StopStatusPulse();
            }
            else
            {
                StartAmbientAuroraBreath();
                UpdateStatusPulse();
            }

            if (minimized && _vm.MinimizeToTray)
            {
                _tray.SetVisible(true, $"HOYORedirectX · {_vm.SelectedGame?.DisplayName}");
                Hide();
            }
        };

        SizeChanged += (_, _) => UpdateLiquidNavPill(animate: false);

        Closed += (_, _) =>
        {
            _vm.PropertyChanged -= OnViewModelPropertyChanged;
            _tray.Dispose();
            _vm.Dispose();
        };

        Loaded += (_, _) =>
        {
            SidebarBorder.Width = _vm.SidebarWidth;
            ApplyAmbientGlow(_vm.SelectedGame, animate: false);
            StartAmbientAuroraBreath();
            UpdateStatusPulse();
            if (_vm.IsInfoOpen) AnimateInfoBarEntrance();
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
            {
                UpdateLiquidNavPill(animate: false);
                PlayHeroSheen();
            });
        };
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (_isExplicitExit) return;

        string action = _vm.CloseButtonAction;
        if (string.Equals(action, "exit", StringComparison.OrdinalIgnoreCase))
            return;

        if (string.Equals(action, "tray", StringComparison.OrdinalIgnoreCase))
        {
            e.Cancel = true;
            HideToTray();
            return;
        }

        // Default ("ask"): prompt user whether to minimize to tray or exit directly
        var dlg = new CloseActionDialog { Owner = this };
        if (dlg.ShowDialog() != true)
        {
            e.Cancel = true;
            return;
        }

        if (dlg.RememberChoice)
            _vm.SetCloseButtonAction(dlg.SelectedAction);

        if (string.Equals(dlg.SelectedAction, "tray", StringComparison.OrdinalIgnoreCase))
        {
            e.Cancel = true;
            HideToTray();
        }
    }

    private void HideToTray()
    {
        _vm.SetWindowMinimized(true);
        _tray.SetVisible(true, $"HOYORedirectX · {_vm.SelectedGame?.DisplayName}");
        Hide();
    }

    public void StartHiddenInTray()
    {
        _vm.SetWindowMinimized(true);
        _tray.SetVisible(true, $"HOYORedirectX · {_vm.SelectedGame?.DisplayName}");
    }

    public void RestoreFromTrayOrMinimized()
    {
        _vm.SetWindowMinimized(false);
        Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
        StartAmbientAuroraBreath();
        UpdateStatusPulse();
        if (Content is FrameworkElement root)
            MotionHelper.PlayWindowPopIn(root, fromScale: 0.975, fromY: 10, durationMs: 220);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsSidebarExpanded))
        {
            AnimateSidebarWidth(_vm.SidebarWidth);
        }
        else if (e.PropertyName == nameof(MainViewModel.SelectedGame))
        {
            _lastGameSwitchTickMs = Environment.TickCount64;
            ApplyAmbientGlow(_vm.SelectedGame, animate: true);
            UpdateLiquidNavPill(animate: true);
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Render, () =>
            {
                PlayContentTransition();
                PlayHeroSheen();
            });
        }
        else if (e.PropertyName == nameof(MainViewModel.ActiveTabIndex))
        {
            UpdateLiquidNavPill(animate: true);
            PlayContentTransition();
        }
        else if (e.PropertyName == nameof(MainViewModel.IsRedirectEnabled))
        {
            UpdateStatusPulse();
            bool justSwitchedGame = Environment.TickCount64 - _lastGameSwitchTickMs < 800;
            if (!justSwitchedGame)
            {
                MotionHelper.PlayPop(StatusPillBorder);
                if (_vm.IsRedirectEnabled)
                    PlayHeroSheen();
            }
        }
        else if (e.PropertyName == nameof(MainViewModel.IsHandoffActive))
        {
            UpdateStatusPulse();
        }
        else if (e.PropertyName == nameof(MainViewModel.IsInfoOpen))
        {
            if (_vm.IsInfoOpen) AnimateInfoBarEntrance();
            else AnimateInfoBarExit();
        }
    }

    private void AnimateSidebarWidth(double targetWidth)
    {
        var anim = new DoubleAnimation
        {
            To = targetWidth,
            Duration = TimeSpan.FromMilliseconds(280),
            EasingFunction = MotionHelper.SmoothOut
        };
        SidebarBorder.BeginAnimation(WidthProperty, anim);
    }

    private void PlayContentTransition()
    {
        if (_vm.IsWorkspaceTab)
        {
            PlayStaggeredWorkspaceEntrance();
            return;
        }

        if (!MotionHelper.IsMotionEnabled) return;
        var fade = new DoubleAnimation { From = 0.0, To = 1.0, Duration = TimeSpan.FromMilliseconds(260), EasingFunction = MotionHelper.CubicOut };
        var slide = new DoubleAnimation { From = 24, To = 0, Duration = TimeSpan.FromMilliseconds(320), EasingFunction = MotionHelper.SmoothOut };
        ContentHost.BeginAnimation(OpacityProperty, fade);
        ContentSlideTransform.BeginAnimation(TranslateTransform.YProperty, slide);
    }

    private void PlayStaggeredWorkspaceEntrance()
    {
        if (!MotionHelper.IsMotionEnabled) return;
        MotionHelper.PlayStaggeredEntrance(HeroCardBorder, delayMs: 0, fromY: 14, durationMs: 260);
        MotionHelper.PlayStaggeredEntrance(ProfileModeCard, delayMs: 35, fromY: 16, durationMs: 270);
        MotionHelper.PlayStaggeredEntrance(PipelineCard, delayMs: 70, fromY: 18, durationMs: 280);

        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
        {
            int count = Math.Min(_vm.Targets.Count, 6);
            for (int i = 0; i < count; i++)
            {
                if (PipelineItemsControl.ItemContainerGenerator.ContainerFromIndex(i) is FrameworkElement container)
                    MotionHelper.PlayStaggeredEntrance(container, delayMs: 95 + i * 30, fromY: 12, durationMs: 230);
            }
        });
    }

    private void PlayHeroSheen()
    {
        long now = Environment.TickCount64;
        if (now - _lastSheenTickMs < 950) return;
        _lastSheenTickMs = now;

        double w = HeroCardBorder.ActualWidth > 0 ? HeroCardBorder.ActualWidth : 680;
        MotionHelper.PlaySheenSweep(HeroSheenRect, HeroSheenTranslate, w);
    }

    private void AnimateInfoBarEntrance()
    {
        FloatingToastContainer.Visibility = Visibility.Visible;
        FloatingToastContainer.IsHitTestVisible = true;
        if (!MotionHelper.IsMotionEnabled)
        {
            FloatingToastContainer.Opacity = 1;
            ToastScale.ScaleX = 1;
            ToastScale.ScaleY = 1;
            ToastTranslate.Y = 0;
            return;
        }

        FloatingToastContainer.Opacity = 1;
        ToastScale.ScaleX = 1;
        ToastScale.ScaleY = 1;
        ToastTranslate.Y = 0;

        var dur = TimeSpan.FromMilliseconds(230);
        FloatingToastContainer.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(170)) { EasingFunction = MotionHelper.CubicOut, FillBehavior = FillBehavior.Stop });
        ToastScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.95, 1.0, dur) { EasingFunction = MotionHelper.SmoothOut, FillBehavior = FillBehavior.Stop });
        ToastScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.95, 1.0, dur) { EasingFunction = MotionHelper.SmoothOut, FillBehavior = FillBehavior.Stop });
        ToastTranslate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-18, 0, dur) { EasingFunction = MotionHelper.SmoothOut, FillBehavior = FillBehavior.Stop });
    }

    private void AnimateInfoBarExit()
    {
        if (FloatingToastContainer.Visibility != Visibility.Visible) return;
        FloatingToastContainer.IsHitTestVisible = false;
        if (!MotionHelper.IsMotionEnabled)
        {
            FloatingToastContainer.Visibility = Visibility.Collapsed;
            return;
        }

        var dur = TimeSpan.FromMilliseconds(170);
        var fade = new DoubleAnimation(0, dur) { EasingFunction = MotionHelper.CubicOut };
        fade.Completed += (_, _) =>
        {
            if (!_vm.IsInfoOpen)
                FloatingToastContainer.Visibility = Visibility.Collapsed;
        };
        FloatingToastContainer.BeginAnimation(OpacityProperty, fade);
        ToastScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.96, dur) { EasingFunction = MotionHelper.CubicOut });
        ToastScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.96, dur) { EasingFunction = MotionHelper.CubicOut });
        ToastTranslate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-14, dur) { EasingFunction = MotionHelper.CubicOut });
    }

    private void StartAmbientAuroraBreath()
    {
        if (!MotionHelper.IsMotionEnabled) return;

        // GPU-cached opacity + outward-only (>= 1.0) scale breath:
        // stays silky at 120Hz via GPU sub-pixel bilinear scaling without ever exposing rectangle edges.
        var pDur = TimeSpan.FromSeconds(6.0);
        var sDur = TimeSpan.FromSeconds(7.5);

        GlowPrimaryRect.BeginAnimation(OpacityProperty, new DoubleAnimation(0.72, 1.0, pDur)
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = MotionHelper.SineInOut
        });
        var pScale = new DoubleAnimation(1.00, 1.08, pDur)
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = MotionHelper.SineInOut
        };
        GlowPrimaryScale.BeginAnimation(ScaleTransform.ScaleXProperty, pScale);
        GlowPrimaryScale.BeginAnimation(ScaleTransform.ScaleYProperty, pScale);

        GlowSecondaryRect.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, 0.70, sDur)
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = MotionHelper.SineInOut
        });
        var sScale = new DoubleAnimation(1.08, 1.00, sDur)
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = MotionHelper.SineInOut
        };
        GlowSecondaryScale.BeginAnimation(ScaleTransform.ScaleXProperty, sScale);
        GlowSecondaryScale.BeginAnimation(ScaleTransform.ScaleYProperty, sScale);
    }

    private void StopAmbientAuroraBreath()
    {
        GlowPrimaryRect.BeginAnimation(OpacityProperty, null);
        GlowPrimaryScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        GlowPrimaryScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        GlowSecondaryRect.BeginAnimation(OpacityProperty, null);
        GlowSecondaryScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        GlowSecondaryScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        GlowPrimaryRect.Opacity = 1.0;
        GlowPrimaryScale.ScaleX = 1.0;
        GlowPrimaryScale.ScaleY = 1.0;
        GlowSecondaryRect.Opacity = 1.0;
        GlowSecondaryScale.ScaleX = 1.0;
        GlowSecondaryScale.ScaleY = 1.0;
    }

    private void UpdateStatusPulse()
    {
        if (!MotionHelper.IsMotionEnabled || (!_vm.IsRedirectEnabled && !_vm.IsHandoffActive))
        {
            StopStatusPulse();
            return;
        }

        var period = TimeSpan.FromMilliseconds(_vm.IsHandoffActive ? 800 : 1650);
        var scaleAnim = new DoubleAnimation(1.0, 2.8, period)
        {
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = MotionHelper.CubicOut
        };
        var opacityAnim = new DoubleAnimation(0.92, 0.0, period)
        {
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = MotionHelper.CubicOut
        };

        StatusDotRingScale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleAnim);
        StatusDotRingScale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleAnim);
        StatusDotRing.BeginAnimation(OpacityProperty, opacityAnim);
    }

    private void StopStatusPulse()
    {
        StatusDotRingScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        StatusDotRingScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        StatusDotRing.BeginAnimation(OpacityProperty, null);
        StatusDotRing.Opacity = 0;
        StatusDotRingScale.ScaleX = 1;
        StatusDotRingScale.ScaleY = 1;
    }

    private void OnGamesScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_vm.IsWorkspaceTab)
            UpdateLiquidNavPill(animate: false);
    }

    private void UpdateLiquidNavPill(bool animate)
    {
        FrameworkElement? target = null;
        System.Windows.Media.Color accentColor = ParseAccentOrDefault(_vm.SelectedGame?.AccentHex).Primary;

        if (_vm.ActiveTabIndex == 0 && _vm.SelectedGame is not null)
        {
            int idx = _vm.Games.IndexOf(_vm.SelectedGame);
            if (idx >= 0)
                target = GamesItemsControl.ItemContainerGenerator.ContainerFromIndex(idx) as FrameworkElement;
        }
        else if (_vm.ActiveTabIndex == 1)
        {
            target = NavDiagButton;
        }
        else if (_vm.ActiveTabIndex == 2)
        {
            target = NavSettingsButton;
        }
        else if (_vm.ActiveTabIndex == 3)
        {
            target = NavHistoryButton;
        }

        if (target is null || target.ActualHeight <= 0)
        {
            LiquidNavPill.Opacity = 0;
            if (animate)
            {
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
                    UpdateLiquidNavPill(animate: false));
            }
            return;
        }

        System.Windows.Point pt = target.TranslatePoint(new System.Windows.Point(0, target.ActualHeight / 2.0), SidebarInnerGrid);
        double destY = pt.Y - (LiquidNavPill.Height / 2.0);
        // Subtract bottom margin offset on game items (Margin="0,0,0,6")
        if (_vm.ActiveTabIndex == 0)
            destY -= 3.0;

        if (!animate || !MotionHelper.IsMotionEnabled || LiquidNavPill.Opacity < 0.1)
        {
            LiquidPillTranslate.BeginAnimation(TranslateTransform.YProperty, null);
            LiquidPillTranslate.Y = destY;
            LiquidPillScale.ScaleY = 1.0;
            LiquidPillBrush.Color = accentColor;
            LiquidPillGlow.Color = accentColor;
            LiquidNavPill.Opacity = 1;
            return;
        }

        double distance = Math.Abs(destY - LiquidPillTranslate.Y);
        var colorDur = TimeSpan.FromMilliseconds(220);
        LiquidPillBrush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(accentColor, colorDur) { EasingFunction = MotionHelper.CubicOut });
        LiquidPillGlow.Color = accentColor;

        // When crossing the large empty gap between top games and bottom nav, fade-pop cleanly
        // instead of streaking 500px across empty sidebar space.
        if (distance > 160)
        {
            LiquidPillTranslate.BeginAnimation(TranslateTransform.YProperty, null);
            LiquidPillTranslate.Y = destY;
            LiquidNavPill.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(170)) { EasingFunction = MotionHelper.CubicOut });
            LiquidPillScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.35, 1.0, TimeSpan.FromMilliseconds(200)) { EasingFunction = MotionHelper.SoftBackOut });
            return;
        }

        var moveDur = TimeSpan.FromMilliseconds(230);
        LiquidPillTranslate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(destY, moveDur)
        {
            EasingFunction = MotionHelper.SmoothOut
        });

        var stretch = new DoubleAnimationUsingKeyFrames();
        stretch.KeyFrames.Add(new EasingDoubleKeyFrame(1.38, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(85)), MotionHelper.CubicOut));
        stretch.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(moveDur), MotionHelper.SoftBackOut));
        LiquidPillScale.BeginAnimation(ScaleTransform.ScaleYProperty, stretch);
        LiquidNavPill.Opacity = 1;
    }

    private void OnTargetCardMouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_isDraggingTarget || !MotionHelper.IsMotionEnabled || sender is not Border card) return;
        if (card.RenderTransform is TranslateTransform tt && !tt.IsFrozen)
            tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-1.5, TimeSpan.FromMilliseconds(120)) { EasingFunction = MotionHelper.CubicOut });
        if (TryFindResource("SubtleFillColorTertiaryBrush") is System.Windows.Media.Brush hoverBg)
            card.Background = hoverBg;
    }

    private void OnTargetCardMouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_isDraggingTarget || sender is not Border card) return;
        if (MotionHelper.IsMotionEnabled && card.RenderTransform is TranslateTransform tt && !tt.IsFrozen)
            tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(140)) { EasingFunction = MotionHelper.CubicOut });
        if (TryFindResource("SubtleFillColorSecondaryBrush") is System.Windows.Media.Brush defBg)
            card.Background = defBg;
    }

    private void ApplyAmbientGlow(GameNavItemViewModel? game, bool animate)
    {
        (System.Windows.Media.Color pBase, System.Windows.Media.Color sBase) = game?.Id.ToLowerInvariant() switch
        {
            GameCatalog.StarRailId => (System.Windows.Media.Color.FromRgb(0x8E, 0x7C, 0xE8), System.Windows.Media.Color.FromRgb(0x64, 0xAE, 0xF5)),
            GameCatalog.ZenlessId  => (System.Windows.Media.Color.FromRgb(0xE5, 0x8B, 0x52), System.Windows.Media.Color.FromRgb(0x45, 0xC4, 0xA0)),
            _ => ParseAccentOrDefault(game?.AccentHex)
        };

        var pCore = System.Windows.Media.Color.FromArgb(0x58, pBase.R, pBase.G, pBase.B);
        var pMid  = System.Windows.Media.Color.FromArgb(0x20, pBase.R, pBase.G, pBase.B);
        var sCore = System.Windows.Media.Color.FromArgb(0x3E, sBase.R, sBase.G, sBase.B);
        var sMid  = System.Windows.Media.Color.FromArgb(0x16, sBase.R, sBase.G, sBase.B);
        var hero  = System.Windows.Media.Color.FromArgb(0x2C, pBase.R, pBase.G, pBase.B);
        bool isDark = Wpf.Ui.Appearance.ApplicationThemeManager.GetAppTheme() == Wpf.Ui.Appearance.ApplicationTheme.Dark;
        byte sheenR = isDark ? (byte)((255 * 3 + pBase.R) / 4) : (byte)((255 + pBase.R * 2) / 3);
        byte sheenG = isDark ? (byte)((255 * 3 + pBase.G) / 4) : (byte)((255 + pBase.G * 2) / 3);
        byte sheenB = isDark ? (byte)((255 * 3 + pBase.B) / 4) : (byte)((255 + pBase.B * 2) / 3);
        var sheenCore = System.Windows.Media.Color.FromArgb(isDark ? (byte)0x78 : (byte)0x54, sheenR, sheenG, sheenB);
        var sheenEdge = System.Windows.Media.Color.FromArgb(0x00, sheenR, sheenG, sheenB);

        if (!animate)
        {
            GlowPrimaryCore.Color = pCore;
            GlowPrimaryMid.Color = pMid;
            GlowSecondaryCore.Color = sCore;
            GlowSecondaryMid.Color = sMid;
            HeroWashStart.Color = hero;
            HeroSheenEdgeL.Color = sheenEdge;
            HeroSheenCore.Color = sheenCore;
            HeroSheenEdgeR.Color = sheenEdge;
            return;
        }

        var dur = TimeSpan.FromMilliseconds(380);
        AnimateStopColor(GlowPrimaryCore, pCore, dur);
        AnimateStopColor(GlowPrimaryMid, pMid, dur);
        AnimateStopColor(GlowSecondaryCore, sCore, dur);
        AnimateStopColor(GlowSecondaryMid, sMid, dur);
        AnimateStopColor(HeroWashStart, hero, dur);
        HeroSheenEdgeL.Color = sheenEdge;
        HeroSheenCore.Color = sheenCore;
        HeroSheenEdgeR.Color = sheenEdge;
    }

    private static void AnimateStopColor(GradientStop stop, System.Windows.Media.Color target, TimeSpan duration)
    {
        System.Windows.Media.Color from = stop.Color;
        stop.Color = target;
        var anim = new ColorAnimation(from, target, duration)
        {
            EasingFunction = EaseOut,
            FillBehavior = FillBehavior.Stop
        };
        Timeline.SetDesiredFrameRate(anim, 60);
        stop.BeginAnimation(GradientStop.ColorProperty, anim);
    }

    private static (System.Windows.Media.Color Primary, System.Windows.Media.Color Secondary) ParseAccentOrDefault(string? hex)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(hex))
            {
                var c = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex);
                return (c, System.Windows.Media.Color.FromRgb(0xE0, 0xB8, 0x66));
            }
        }
        catch { }
        return (System.Windows.Media.Color.FromRgb(0x4A, 0x90, 0xE2), System.Windows.Media.Color.FromRgb(0xE0, 0xB8, 0x66));
    }

    private void OnOpenFeatureGuideClick(object sender, RoutedEventArgs e)
    {
        var dlg = new FeatureGuideDialog { Owner = this };
        dlg.ShowDialog();
    }

    // Live drag-and-reorder for Launch Target Pipeline:
    // Holding the mouse button shows a floating ghost card following the cursor continuously,
    // while sibling cards smoothly squeeze and swap positions in real time.
    private void OnTargetPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (IsInsideInteractiveControl(e.OriginalSource as DependencyObject))
            return;

        if (sender is not Border card || card.DataContext is not TargetItemViewModel item)
            return;

        if (_vm.Targets.Count <= 1)
            return;

        _dragCandidate = item;
        _dragSourceCard = card;
        _dragStartWindowPos = e.GetPosition(this);
        _dragPointerOffset = e.GetPosition(card);
        _dragOrderChanged = false;
    }

    private void OnWindowPreviewMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_dragCandidate is null) return;

        if (e.LeftButton != MouseButtonState.Pressed)
        {
            FinishTargetDrag(commit: true);
            return;
        }

        System.Windows.Point windowPos = e.GetPosition(this);

        if (!_isDraggingTarget)
        {
            if (Math.Abs(windowPos.X - _dragStartWindowPos.X) < 5 &&
                Math.Abs(windowPos.Y - _dragStartWindowPos.Y) < 5)
                return;

            BeginTargetDrag(windowPos);
        }

        UpdateDragGhostPosition(windowPos);
        UpdateLiveReorder(e.GetPosition(PipelineItemsControl));
    }

    private void OnWindowPreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragCandidate is not null || _isDraggingTarget)
            FinishTargetDrag(commit: true);
    }

    private void OnWindowLostMouseCapture(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_isDraggingTarget)
            FinishTargetDrag(commit: true);
    }

    private void OnWindowPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _isDraggingTarget)
        {
            FinishTargetDrag(commit: true);
            e.Handled = true;
        }
    }

    private void BeginTargetDrag(System.Windows.Point windowPos)
    {
        if (_dragCandidate is null || _dragSourceCard is null) return;

        _isDraggingTarget = true;
        _dragCandidate.IsBeingDragged = true;
        if (_dragSourceCard.RenderTransform is TranslateTransform dragTt && !dragTt.IsFrozen)
            dragTt.BeginAnimation(TranslateTransform.YProperty, null);

        double cardWidth = _dragSourceCard.ActualWidth;
        double cardHeight = _dragSourceCard.ActualHeight;

        var ghostBrush = new VisualBrush(_dragSourceCard)
        {
            Stretch = Stretch.None,
            AlignmentX = AlignmentX.Left,
            AlignmentY = AlignmentY.Top
        };

        var scale = new ScaleTransform(1.0, 1.0);
        _dragGhostCard = new Border
        {
            Width = cardWidth,
            Height = cardHeight,
            CornerRadius = new CornerRadius(12),
            Opacity = 0.92,
            Background = ghostBrush,
            BorderThickness = new Thickness(1.5),
            BorderBrush = TryFindResource("SystemAccentColorPrimaryBrush") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.DodgerBlue,
            RenderTransformOrigin = new System.Windows.Point(0.5, 0.5),
            RenderTransform = scale,
            Effect = new DropShadowEffect
            {
                BlurRadius = 22,
                ShadowDepth = 6,
                Opacity = 0.34,
                Color = System.Windows.Media.Colors.Black
            }
        };

        DragOverlayCanvas.Children.Clear();
        DragOverlayCanvas.Children.Add(_dragGhostCard);
        UpdateDragGhostPosition(windowPos);

        // Smooth lift-up scale animation when drag starts
        var liftAnim = new DoubleAnimation(1.0, 1.025, TimeSpan.FromMilliseconds(120)) { EasingFunction = EaseOut };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, liftAnim);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, liftAnim);

        Mouse.Capture(this);
        Mouse.OverrideCursor = System.Windows.Input.Cursors.SizeAll;
    }

    private void UpdateDragGhostPosition(System.Windows.Point windowPos)
    {
        if (_dragGhostCard is null) return;
        Canvas.SetLeft(_dragGhostCard, windowPos.X - _dragPointerOffset.X);
        Canvas.SetTop(_dragGhostCard, windowPos.Y - _dragPointerOffset.Y);
    }

    private void UpdateLiveReorder(System.Windows.Point pointerInPipeline)
    {
        if (_dragCandidate is null || _dragGhostCard is null) return;

        int currentIdx = _vm.Targets.IndexOf(_dragCandidate);
        if (currentIdx < 0) return;

        double ghostCenterY = pointerInPipeline.Y - _dragPointerOffset.Y + (_dragGhostCard.Height / 2.0);
        int targetIdx = currentIdx;

        for (int i = 0; i < _vm.Targets.Count; i++)
        {
            if (PipelineItemsControl.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement container)
                continue;

            System.Windows.Point topLeft = container.TranslatePoint(new System.Windows.Point(0, 0), PipelineItemsControl);
            double itemMidY = topLeft.Y + (container.ActualHeight / 2.0);

            if (i < currentIdx && ghostCenterY < itemMidY)
            {
                targetIdx = i;
                break;
            }
            if (i > currentIdx && ghostCenterY > itemMidY)
            {
                targetIdx = i;
            }
        }

        if (targetIdx == currentIdx) return;

        // Snapshot sibling Y positions before swapping so we can animate their smooth glide
        var beforeY = new Dictionary<TargetItemViewModel, double>();
        for (int i = 0; i < _vm.Targets.Count; i++)
        {
            TargetItemViewModel item = _vm.Targets[i];
            if (ReferenceEquals(item, _dragCandidate)) continue;
            if (PipelineItemsControl.ItemContainerGenerator.ContainerFromIndex(i) is FrameworkElement c)
                beforeY[item] = c.TranslatePoint(new System.Windows.Point(0, 0), PipelineItemsControl).Y;
        }

        if (!_vm.MoveTargetLive(currentIdx, targetIdx))
            return;

        _dragOrderChanged = true;
        PipelineItemsControl.UpdateLayout();

        // Animate displaced sibling cards smoothly into their new positions
        for (int i = 0; i < _vm.Targets.Count; i++)
        {
            TargetItemViewModel item = _vm.Targets[i];
            if (!beforeY.TryGetValue(item, out double oldY)) continue;
            if (PipelineItemsControl.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement container) continue;

            double newY = container.TranslatePoint(new System.Windows.Point(0, 0), PipelineItemsControl).Y;
            double deltaY = oldY - newY;
            if (Math.Abs(deltaY) < 1) continue;

            Border? card = FindVisualChild<Border>(container);
            if (card is null) continue;

            if (card.RenderTransform is not TranslateTransform tt || tt.IsFrozen)
            {
                tt = new TranslateTransform();
                card.RenderTransform = tt;
            }

            var glide = new DoubleAnimation(deltaY, 0, TimeSpan.FromMilliseconds(160)) { EasingFunction = EaseOut };
            tt.BeginAnimation(TranslateTransform.YProperty, glide);
        }
    }

    private void FinishTargetDrag(bool commit)
    {
        bool wasDragging = _isDraggingTarget;
        bool changed = _dragOrderChanged;
        TargetItemViewModel? dragged = _dragCandidate;

        _isDraggingTarget = false;
        _dragOrderChanged = false;
        _dragCandidate = null;
        _dragSourceCard = null;

        if (dragged is not null)
            dragged.IsBeingDragged = false;

        DragOverlayCanvas.Children.Clear();
        _dragGhostCard = null;

        if (Mouse.Captured == this)
            Mouse.Capture(null);
        Mouse.OverrideCursor = null;

        if (wasDragging && commit && changed)
            _vm.CommitTargetReorder();
    }

    private static bool IsInsideInteractiveControl(DependencyObject? source)
    {
        DependencyObject? cur = source;
        while (cur is not null)
        {
            if (cur is System.Windows.Controls.Primitives.ButtonBase || cur is System.Windows.Controls.TextBox || cur is System.Windows.Controls.ComboBox)
                return true;
            cur = VisualTreeHelper.GetParent(cur);
        }
        return false;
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
