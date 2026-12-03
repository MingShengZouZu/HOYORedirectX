using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace HOYORedirectX.App.Views;

public partial class TrayMenuWindow : Window
{
    private readonly Action _onShow;
    private readonly Action _onLaunch;
    private readonly Action _onToggleRedirect;
    private readonly Action<string> _onSelectGame;
    private readonly Action<string> _onSelectProfile;
    private readonly Action _onExit;
    private readonly System.Drawing.Point _anchorScreenPx;
    private bool _closing;

    public TrayMenuWindow(
        System.Drawing.Point anchorScreenPx,
        bool isRedirectEnabled,
        IEnumerable<(string Id, string Name, bool Selected)> games,
        IEnumerable<(string Id, string Name, bool Selected)> profiles,
        Action onShow,
        Action onLaunch,
        Action onToggleRedirect,
        Action<string> onSelectGame,
        Action<string> onSelectProfile,
        Action onExit)
    {
        InitializeComponent();
        _anchorScreenPx = anchorScreenPx;
        _onShow = onShow;
        _onLaunch = onLaunch;
        _onToggleRedirect = onToggleRedirect;
        _onSelectGame = onSelectGame;
        _onSelectProfile = onSelectProfile;
        _onExit = onExit;

        var gameList = games.ToList();
        var profileList = profiles.ToList();
        string curGame = gameList.FirstOrDefault(g => g.Selected).Name ?? "";
        string curProfile = profileList.FirstOrDefault(p => p.Selected).Name ?? "";
        SubtitleText.Text = string.IsNullOrEmpty(curGame) ? "启动重定向" : $"{curGame} · {curProfile}";

        ApplyRedirectBadge(isRedirectEnabled);

        Style itemStyle = (Style)Resources["TrayMenuItemStyle"];

        foreach (var (id, name, selected) in gameList)
        {
            string captured = id;
            GamesPanel.Children.Add(BuildChoiceButton(itemStyle, name, selected, () =>
            {
                SafeClose();
                _onSelectGame(captured);
            }));
        }

        foreach (var (id, name, selected) in profileList)
        {
            string captured = id;
            ProfilesPanel.Children.Add(BuildChoiceButton(itemStyle, name, selected, () =>
            {
                SafeClose();
                _onSelectProfile(captured);
            }));
        }

        Loaded += OnLoaded;
        Deactivated += (_, _) => SafeClose();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                SafeClose();
                e.Handled = true;
            }
        };
    }

    private void ApplyRedirectBadge(bool enabled)
    {
        System.Windows.Media.Color fg = enabled
            ? System.Windows.Media.Color.FromRgb(0x3A, 0xA7, 0x6D)
            : System.Windows.Media.Color.FromRgb(0x84, 0x92, 0xA6);
        System.Windows.Media.Color bg = enabled
            ? System.Windows.Media.Color.FromArgb(0x26, 0x3A, 0xA7, 0x6D)
            : System.Windows.Media.Color.FromArgb(0x1E, 0x84, 0x92, 0xA6);
        System.Windows.Media.Color border = enabled
            ? System.Windows.Media.Color.FromArgb(0x70, 0x3A, 0xA7, 0x6D)
            : System.Windows.Media.Color.FromArgb(0x4A, 0x84, 0x92, 0xA6);

        RedirectBadge.Background = new SolidColorBrush(bg);
        RedirectBadge.BorderBrush = new SolidColorBrush(border);
        RedirectDot.Fill = new SolidColorBrush(fg);
        RedirectBadgeText.Foreground = new SolidColorBrush(fg);
        RedirectBadgeText.Text = enabled ? "已接管" : "已关闭";
    }

    private System.Windows.Controls.Button BuildChoiceButton(Style style, string label, bool selected, Action onClick)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        if (selected)
        {
            var dot = new Ellipse
            {
                Width = 6.5,
                Height = 6.5,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Fill = TryFindResource("SystemAccentColorPrimaryBrush") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.DodgerBlue
            };
            Grid.SetColumn(dot, 0);
            grid.Children.Add(dot);
        }

        var text = new TextBlock
        {
            Text = label,
            FontSize = 12.5,
            FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);

        var btn = new System.Windows.Controls.Button
        {
            Style = style,
            Padding = new Thickness(8, 6, 10, 6),
            Content = grid
        };
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        double scaleX = dpi.DpiScaleX <= 0 ? 1.0 : dpi.DpiScaleX;
        double scaleY = dpi.DpiScaleY <= 0 ? 1.0 : dpi.DpiScaleY;

        System.Drawing.Rectangle workPx = System.Windows.Forms.Screen.FromPoint(_anchorScreenPx).WorkingArea;
        double workLeft = workPx.Left / scaleX;
        double workTop = workPx.Top / scaleY;
        double workRight = workPx.Right / scaleX;
        double workBottom = workPx.Bottom / scaleY;

        double anchorX = _anchorScreenPx.X / scaleX;
        double anchorY = _anchorScreenPx.Y / scaleY;

        double left = anchorX - ActualWidth + 18;
        double top = anchorY - ActualHeight + 10;

        if (left < workLeft) left = workLeft + 4;
        if (left + ActualWidth > workRight) left = workRight - ActualWidth - 4;
        if (top < workTop) top = anchorY;
        if (top + ActualHeight > workBottom) top = workBottom - ActualHeight - 4;

        Left = left;
        Top = top;

        Activate();
        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(110))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        BeginAnimation(OpacityProperty, fade);
    }

    private void SafeClose()
    {
        if (_closing) return;
        _closing = true;
        Close();
    }

    private void OnShowClick(object sender, RoutedEventArgs e) { SafeClose(); _onShow(); }
    private void OnLaunchClick(object sender, RoutedEventArgs e) { SafeClose(); _onLaunch(); }
    private void OnToggleRedirectClick(object sender, RoutedEventArgs e) { SafeClose(); _onToggleRedirect(); }
    private void OnExitClick(object sender, RoutedEventArgs e) { SafeClose(); _onExit(); }
}
