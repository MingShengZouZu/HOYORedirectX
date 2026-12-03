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
            if (minimized && _vm.MinimizeToTray)
            {
                _tray.SetVisible(true, $"HOYORedirectX · {_vm.SelectedGame?.DisplayName}");
                Hide();
            }
        };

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

    public void RestoreFromTrayOrMinimized()
    {
        _vm.SetWindowMinimized(false);
        Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsSidebarExpanded))
        {
            AnimateSidebarWidth(_vm.SidebarWidth);
        }
        else if (e.PropertyName == nameof(MainViewModel.SelectedGame))
        {
            ApplyAmbientGlow(_vm.SelectedGame, animate: true);
            PlayContentTransition();
        }
        else if (e.PropertyName == nameof(MainViewModel.ActiveTabIndex))
        {
            PlayContentTransition();
        }
    }

    private void AnimateSidebarWidth(double targetWidth)
    {
        var anim = new DoubleAnimation
        {
            To = targetWidth,
            Duration = TimeSpan.FromMilliseconds(220),
            EasingFunction = EaseOut
        };
        SidebarBorder.BeginAnimation(WidthProperty, anim);
    }

    private void PlayContentTransition()
    {
        var fade = new DoubleAnimation { From = 0.45, To = 1.0, Duration = TimeSpan.FromMilliseconds(180), EasingFunction = EaseOut };
        var slide = new DoubleAnimation { From = 10, To = 0, Duration = TimeSpan.FromMilliseconds(180), EasingFunction = EaseOut };
        ContentHost.BeginAnimation(OpacityProperty, fade);
        ContentSlideTransform.BeginAnimation(TranslateTransform.YProperty, slide);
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

        if (!animate)
        {
            GlowPrimaryCore.Color = pCore;
            GlowPrimaryMid.Color = pMid;
            GlowSecondaryCore.Color = sCore;
            GlowSecondaryMid.Color = sMid;
            HeroWashStart.Color = hero;
            return;
        }

        var dur = TimeSpan.FromMilliseconds(320);
        GlowPrimaryCore.BeginAnimation(GradientStop.ColorProperty, new ColorAnimation(pCore, dur) { EasingFunction = EaseOut });
        GlowPrimaryMid.BeginAnimation(GradientStop.ColorProperty, new ColorAnimation(pMid, dur) { EasingFunction = EaseOut });
        GlowSecondaryCore.BeginAnimation(GradientStop.ColorProperty, new ColorAnimation(sCore, dur) { EasingFunction = EaseOut });
        GlowSecondaryMid.BeginAnimation(GradientStop.ColorProperty, new ColorAnimation(sMid, dur) { EasingFunction = EaseOut });
        HeroWashStart.BeginAnimation(GradientStop.ColorProperty, new ColorAnimation(hero, dur) { EasingFunction = EaseOut });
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
