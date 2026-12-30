using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Media;
using AvaloniaHelloWorld.Wayland;

namespace AvaloniaHelloWorld.Shell.Components;

public sealed class BottomShelf : UserControl
{
    private Button _launcherButton = null!;
    private StackPanel _appsPanel = null!;
    private Button _keyboardButton = null!;
    private Button _statusPillButton = null!;
    private PathIcon _trayWifiIcon = null!;
    private TextBlock _trayDateTimeText = null!;

    public event Action? LauncherToggleRequested;
    public event Action? KeyboardToggleRequested;
    public event Action? OverviewToggleRequested;
    public event Action? QuickSettingsToggleRequested;
    public event Action<Desktop.DesktopAppEntry>? PinnedAppClicked;
    public event Action<WaylandSurfaceView>? RunningAppClicked;
    public event Action<WaylandSurfaceView>? RunningAppCloseRequested;

    public BottomShelf()
    {
        this.Height(58)
            .Content(
                BuildBar(
                    new Grid()
                        .Cols("Auto,*,Auto")
                        .Children(
                            BuildLauncherButton(out _launcherButton),
                            BuildAppsStrip(out _appsPanel),
                            BuildRightTray())));
    }

    private static Border BuildBar(Control child) =>
        new Border()
            .Height(48)
            .Margin(10, 2, 10, 8)
            .CornerRadius(14)
            .Background("#BB171B24")
            .BorderBrush("#33FFFFFF")
            .BorderThickness(1)
            .BoxShadow(BoxShadows.Parse("0 6 24 0 #66000000"))
            .Padding(8, 0)
            .Child(child);

    private Button BuildLauncherButton(out Button button) =>
        new Button()
            .Col(0)
            .Ref(out button)
            .Width(38)
            .Height(38)
            .CornerRadius(19)
            .Background("#232936")
            .Padding(0)
            .VerticalAlignment(VerticalAlignment.Center)
            .HorizontalContentAlignment(HorizontalAlignment.Center)
            .VerticalContentAlignment(VerticalAlignment.Center)
            .Tip("App Launcher")
            .OnClick(_ => LauncherToggleRequested?.Invoke())
            .Content(
                new PathIcon()
                    .Data(Geometry.Parse(ShellIcons.LauncherRingData))
                    .Width(20)
                    .Height(20)
                    .Foreground("#E5E7EB"));

    private static StackPanel BuildAppsStrip(out StackPanel panel) =>
        new StackPanel()
            .Col(1)
            .Ref(out panel)
            .Orientation(Orientation.Horizontal)
            .Spacing(4)
            .HorizontalAlignment(HorizontalAlignment.Center)
            .VerticalAlignment(VerticalAlignment.Center);

    private StackPanel BuildRightTray() =>
        new StackPanel()
            .Col(2)
            .Orientation(Orientation.Horizontal)
            .Spacing(6)
            .VerticalAlignment(VerticalAlignment.Center)
            .Children(
                BuildTrayIconButton(ShellIcons.KeyboardIconData, 16, "On-screen keyboard", false,
                    () => KeyboardToggleRequested?.Invoke(), out _keyboardButton),
                BuildTrayIconButton(ShellIcons.OverviewIconData, 14, "Open apps overview", true,
                    () => OverviewToggleRequested?.Invoke(), out _),
                BuildStatusPill());

    private static Button BuildTrayIconButton(
        string iconData,
        double iconSize,
        string tooltip,
        bool focusable,
        Action onClick,
        out Button button) =>
        new Button()
            .Ref(out button)
            .Width(34)
            .Height(34)
            .CornerRadius(17)
            .Background("#232936")
            .Padding(0)
            .Focusable(focusable)
            .HorizontalContentAlignment(HorizontalAlignment.Center)
            .VerticalContentAlignment(VerticalAlignment.Center)
            .Tip(tooltip)
            .OnClick(_ => onClick())
            .Content(
                new PathIcon()
                    .Data(Geometry.Parse(iconData))
                    .Width(iconSize)
                    .Height(iconSize)
                    .Foreground("#D1D5DB"));

    private Button BuildStatusPill() =>
        new Button()
            .Ref(out _statusPillButton)
            .Height(34)
            .CornerRadius(17)
            .Background("#252A36")
            .Padding(12, 0)
            .VerticalAlignment(VerticalAlignment.Center)
            .HorizontalContentAlignment(HorizontalAlignment.Center)
            .VerticalContentAlignment(VerticalAlignment.Center)
            .Tip("Quick Settings")
            .OnClick(_ => QuickSettingsToggleRequested?.Invoke())
            .Content(
                new StackPanel()
                    .Orientation(Orientation.Horizontal)
                    .Spacing(9)
                    .VerticalAlignment(VerticalAlignment.Center)
                    .Children(
                        new PathIcon()
                            .Ref(out _trayWifiIcon)
                            .Data(Geometry.Parse(ShellIcons.WifiIconData))
                            .Width(14)
                            .Height(14)
                            .Foreground("#E5E7EB"),
                        new PathIcon()
                            .Data(Geometry.Parse(ShellIcons.BatteryIconData))
                            .Width(13)
                            .Height(13)
                            .Foreground("#E5E7EB"),
                        new TextBlock()
                            .Ref(out _trayDateTimeText)
                            .Text("Dec 22, 10:28")
                            .FontSize(12)
                            .FontWeight(FontWeight.Medium)
                            .Foreground("#F3F4F6")
                            .VerticalAlignment(VerticalAlignment.Center)));

    public void SetDateTime(string text) => _trayDateTimeText.Text = text;
    public void SetWifiEnabled(bool enabled) => _trayWifiIcon.Opacity = enabled ? 1.0 : 0.4;

    public void SetLauncherOpen(bool open)
        => _launcherButton.Background = new SolidColorBrush(Color.Parse(open ? "#364055" : "#232936"));

    public void SetQuickSettingsOpen(bool open)
        => _statusPillButton.Background = new SolidColorBrush(Color.Parse(open ? "#364055" : "#252A36"));

    public void SetKeyboardOpen(bool open)
        => _keyboardButton.Background = new SolidColorBrush(Color.Parse(open ? "#364055" : "#232936"));

    public void RebuildApps(
        IReadOnlyList<Desktop.DesktopAppEntry> pinnedApps,
        IReadOnlyList<WaylandSurfaceView> openViews,
        WaylandSurfaceView? activeView,
        IReadOnlyList<Desktop.DesktopAppEntry> allApps,
        Func<XdgToplevelState, Desktop.DesktopAppEntry, bool> matcher,
        Func<XdgToplevelState, string> labelGetter)
    {
        _appsPanel.Children.Clear();
        var representedViews = new HashSet<WaylandSurfaceView>();

        foreach (var pinned in pinnedApps)
        {
            var runningView = openViews.FirstOrDefault(v => matcher(v.Toplevel, pinned));
            if (runningView != null)
                representedViews.Add(runningView);

            var pinnedCopy = pinned;
            _appsPanel.Children.Add(CreateAppButton(
                pinned.Name,
                pinned.IconPath?.Value,
                pinned.BadgeText,
                pinned.AccentHex,
                pinned.ForegroundHex,
                runningView,
                activeView,
                () =>
                {
                    if (runningView != null)
                        RunningAppClicked?.Invoke(runningView);
                    else
                        PinnedAppClicked?.Invoke(pinnedCopy);
                }));
        }

        foreach (var view in openViews)
        {
            if (representedViews.Contains(view))
                continue;

            var label = labelGetter(view.Toplevel);
            var matchedApp = allApps.FirstOrDefault(a => matcher(view.Toplevel, a));
            var iconPath = matchedApp?.IconPath?.Value ?? Xdg.getBestIconPath(48, view.Toplevel.AppId)?.Value;
            var badge = label.Length >= 2
                ? $"{char.ToUpperInvariant(label[0])}{char.ToLowerInvariant(label[1])}"
                : label.ToUpperInvariant();

            var viewCopy = view;
            _appsPanel.Children.Add(CreateAppButton(
                label,
                iconPath,
                badge,
                matchedApp?.AccentHex ?? "#3B82F6",
                matchedApp?.ForegroundHex ?? "#FFFFFF",
                view,
                activeView,
                () => RunningAppClicked?.Invoke(viewCopy)));
        }
    }

    private Control CreateAppButton(
        string tooltip,
        string? iconPath,
        string badgeText,
        string accentHex,
        string foregroundHex,
        WaylandSurfaceView? runningView,
        WaylandSurfaceView? activeView,
        Action onLeftClick)
    {
        var isRunning = runningView != null;
        var isActive = runningView != null && ReferenceEquals(runningView, activeView);
        var hasRealIcon = iconPath != null && Xdg.loadIconImage(48, iconPath) != null;

        var button = new Button()
            .Width(36)
            .Height(36)
            .CornerRadius(18)
            .Padding(0)
            .Background(hasRealIcon ? Brushes.Transparent : new SolidColorBrush(Color.Parse(accentHex)))
            .HorizontalAlignment(HorizontalAlignment.Center)
            .VerticalAlignment(VerticalAlignment.Center)
            .HorizontalContentAlignment(HorizontalAlignment.Center)
            .VerticalContentAlignment(VerticalAlignment.Center)
            .Tip(isRunning ? $"{tooltip} (right-click to close)" : tooltip)
            .OnClick(_ => onLeftClick())
            .Content(ShellIcons.CreateAppIconVisual(iconPath, badgeText, accentHex, foregroundHex, hasRealIcon ? 30 : 36));

        if (runningView != null)
        {
            button.PointerPressed += (_, e) =>
            {
                var kind = e.GetCurrentPoint(button).Properties.PointerUpdateKind;
                if (kind is PointerUpdateKind.RightButtonPressed or PointerUpdateKind.MiddleButtonPressed)
                {
                    RunningAppCloseRequested?.Invoke(runningView);
                    e.Handled = true;
                }
            };
        }

        var wrapper = new Grid()
            .Width(42)
            .Height(42)
            .Margin(1, 0)
            .Children(button);

        if (isRunning)
            wrapper.Children.Add(BuildRunningIndicator(isActive));

        return wrapper;
    }

    private static Border BuildRunningIndicator(bool isActive) =>
        new Border()
            .Width(isActive ? 14 : 5)
            .Height(2.5)
            .CornerRadius(1.5)
            .Background(isActive ? "#F3F4F6" : "#9CA3AF")
            .HorizontalAlignment(HorizontalAlignment.Center)
            .VerticalAlignment(VerticalAlignment.Bottom)
            .Margin(0, 0, 0, 0.5);
}
