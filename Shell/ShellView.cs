using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using AvaloniaHelloWorld.Shell.Components;
using AvaloniaHelloWorld.Wayland;

namespace AvaloniaHelloWorld.Shell;

public sealed class ShellView : UserControl
{
    private readonly WaylandCompositor _compositor;
    private readonly List<Desktop.DesktopAppEntry> _allApps = [];
    private readonly List<Desktop.DesktopAppEntry> _pinnedApps = [];
    private readonly List<WaylandSurfaceView> _openViews = [];
    private readonly DispatcherTimer _clockTimer;

    private readonly Border _wallpaperTintOverlay;
    private readonly Grid _stageContainer;
    private readonly Border _appHost;
    private readonly Border _popupBackdrop;
    private readonly LauncherPopup _launcherPopup;
    private readonly QuickSettingsPopup _quickSettingsPopup;
    private readonly RecentsOverlay _recentsOverlay;
    private readonly WifiSettingsView _wifiSettingsOverlay;
    private readonly StackPanel _notificationsToastPanel;
    private readonly VirtualKeyboardView _virtualKeyboard;
    private readonly Border _nightLightOverlay;
    private readonly Border _brightnessDimOverlay;
    private readonly BottomShelf _bottomShelf;

    private WaylandSurfaceView? _activeView;
    private bool _launcherOpen;
    private bool _quickSettingsOpen;
    private bool _recentsOpen;
    private bool _wifiSettingsOpen;
    private bool _keyboardManualToggle;

    public ShellView(WaylandCompositor compositor, bool isDrm)
    {
        _compositor = compositor;

        var wallpaperBitmap = LoadWallpaperBitmap();

        var root = new Grid()
            .Rows("*,58")
            .Children(
                new Image()
                    .Row(0)
                    .RowSpan(2)
                    .Source(wallpaperBitmap)
                    .Stretch(Stretch.UniformToFill)
                    .IsHitTestVisible(false),

                new Border()
                    .Row(0)
                    .RowSpan(2)
                    .Ref(out _wallpaperTintOverlay)
                    .Background("#330E1117")
                    .IsHitTestVisible(false),

                new Grid()
                    .Row(0)
                    .Ref(out _stageContainer)
                    .ClipToBounds(true)
                    .Background(Brushes.Transparent)
                    .Children(
                        new Border()
                            .Ref(out _appHost)
                            .IsVisible(false)
                            .Background("#000000"),

                        new Border()
                            .Ref(out _popupBackdrop)
                            .IsVisible(false)
                            .Background(Brushes.Transparent)
                            .OnPointerPressed(e =>
                            {
                                CloseAllPopups();
                                e.Handled = true;
                            }),

                        new LauncherPopup()
                            .Ref(out _launcherPopup)
                            .IsVisible(false)
                            .HorizontalAlignment(HorizontalAlignment.Left)
                            .VerticalAlignment(VerticalAlignment.Bottom)
                            .Margin(12, 12, 12, 10),

                        new QuickSettingsPopup()
                            .Ref(out _quickSettingsPopup)
                            .IsVisible(false)
                            .HorizontalAlignment(HorizontalAlignment.Right)
                            .VerticalAlignment(VerticalAlignment.Bottom)
                            .Margin(12, 12, 12, 10),

                        new RecentsOverlay()
                            .Ref(out _recentsOverlay)
                            .IsVisible(false)
                            .HorizontalAlignment(HorizontalAlignment.Center)
                            .VerticalAlignment(VerticalAlignment.Center),

                        new WifiSettingsView()
                            .Ref(out _wifiSettingsOverlay)
                            .IsVisible(false)
                            .HorizontalAlignment(HorizontalAlignment.Center)
                            .VerticalAlignment(VerticalAlignment.Center),

                        new StackPanel()
                            .Ref(out _notificationsToastPanel)
                            .HorizontalAlignment(HorizontalAlignment.Right)
                            .VerticalAlignment(VerticalAlignment.Bottom)
                            .Margin(12, 12, 12, 14)
                            .Spacing(8)
                            .Width(320),

                        new VirtualKeyboardView()
                            .Ref(out _virtualKeyboard)
                            .IsVisible(false)
                            .VerticalAlignment(VerticalAlignment.Bottom)
                            .HorizontalAlignment(HorizontalAlignment.Stretch),

                        new Border()
                            .Ref(out _nightLightOverlay)
                            .IsVisible(false)
                            .IsHitTestVisible(false)
                            .Background("#2EFF9E42"),

                        new Border()
                            .Ref(out _brightnessDimOverlay)
                            .IsHitTestVisible(false)
                            .Background("#000000")
                            .Opacity(0)),

                new BottomShelf()
                    .Row(1)
                    .Ref(out _bottomShelf));

        this.Background("#0E1117").Content(root);

        // Configure components
        var userName = Environment.UserName;
        var initial = string.IsNullOrEmpty(userName) ? "U" : char.ToUpperInvariant(userName[0]).ToString();
        _quickSettingsPopup.Configure(initial, compositor.SocketName, isDrm ? "DRM/KMS" : "Nested");

        _allApps.AddRange(Desktop.loadInstalledApps());
        _pinnedApps.AddRange(_allApps.Where(a => a.IsPinned).Take(8));
        _launcherPopup.SetApps(_allApps);

        WireComponentEvents();

        RebuildShelfApps();
        UpdateClockAndPower();
        _quickSettingsPopup.UpdateOpenAppsCount(_openViews.Count);

        _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _clockTimer.Tick += (_, _) => UpdateClockAndPower();
        _clockTimer.Start();

        _stageContainer.SizeChanged += OnStageSizeChanged;
        KeyDown += OnShellKeyDown;
        DetachedFromVisualTree += (_, _) => _clockTimer.Stop();

        _compositor.ToplevelMapped += OnToplevelMapped;
        _compositor.ToplevelUnmapped += OnToplevelUnmapped;
        _compositor.ToplevelTitleChanged += OnToplevelTitleChanged;
        _compositor.TextInputActiveChanged += OnTextInputActiveChanged;

        _ = _quickSettingsPopup.RefreshSystemStatusAsync();
    }

    private void WireComponentEvents()
    {
        // Launcher
        _launcherPopup.AppLaunchRequested += LaunchAppAndDismiss;

        // Quick Settings
        _quickSettingsPopup.ExitRequested += ExitShell;
        _quickSettingsPopup.ShowDesktopRequested += () => { CloseAllPopups(); ShowDesktop(); };
        _quickSettingsPopup.OverviewRequested += ToggleRecents;
        _quickSettingsPopup.WifiSettingsRequested += OpenWifiSettings;
        _quickSettingsPopup.WifiStateChanged += enabled => _bottomShelf.SetWifiEnabled(enabled);
        _quickSettingsPopup.NightLightChanged += on => _nightLightOverlay.IsVisible = on;
        _quickSettingsPopup.DarkThemeChanged += dark =>
            _wallpaperTintOverlay.Background = new SolidColorBrush(Color.Parse(dark ? "#330E1117" : "#18FFFFFF"));
        _quickSettingsPopup.BrightnessOverlayChanged += opacity => _brightnessDimOverlay.Opacity = opacity;
        _quickSettingsPopup.NotificationRequested += ShowNotification;

        // Recents
        _recentsOverlay.CloseRequested += () => { _recentsOpen = false; UpdatePopupChrome(); };
        _recentsOverlay.AppSelected += ShowApp;
        _recentsOverlay.AppCloseRequested += view => view.RequestClose();

        // Bottom Shelf
        _bottomShelf.LauncherToggleRequested += ToggleLauncher;
        _bottomShelf.KeyboardToggleRequested += () => SetVirtualKeyboardVisible(!_virtualKeyboard.IsVisible, manual: true);
        _bottomShelf.OverviewToggleRequested += ToggleRecents;
        _bottomShelf.QuickSettingsToggleRequested += ToggleQuickSettings;
        _bottomShelf.PinnedAppClicked += app => LaunchAppAndDismiss(app.ExecFile, app.ExecArgs);
        _bottomShelf.RunningAppClicked += ToggleOrActivateView;
        _bottomShelf.RunningAppCloseRequested += view => view.RequestClose();

        // Virtual Keyboard
        _virtualKeyboard.TextSubmitted += text => _activeView?.SendVirtualText(text);
        _virtualKeyboard.SpecialKeyPressed += key => _activeView?.SendEvdevKey(key);
        _virtualKeyboard.HideRequested += () => SetVirtualKeyboardVisible(false, manual: true);

        // Wi-Fi Settings
        _wifiSettingsOverlay.CloseRequested += () => { _wifiSettingsOpen = false; UpdatePopupChrome(); };
        _wifiSettingsOverlay.WifiStateChanged += () => _ = _quickSettingsPopup.RefreshSystemStatusAsync();
    }

    private static Bitmap? LoadWallpaperBitmap()
    {
        try
        {
            using var stream = AssetLoader.Open(new Uri("avares://avalonia/Assets/wallpaper.jpg"));
            return Bitmap.DecodeToWidth(stream, 1280);
        }
        catch
        {
            return null;
        }
    }

    private void ShowNotification(string title, string message)
    {
        if (_quickSettingsPopup.NotificationsMuted)
            return;

        Border card = null!;
        card = new Border()
            .Ref(out card)
            .CornerRadius(14)
            .Background("#CC1C202B")
            .BorderBrush("#44FFFFFF")
            .BorderThickness(1)
            .Padding(14, 10)
            .OnPointerPressed(_ => _notificationsToastPanel.Children.Remove(card))
            .Child(
                new StackPanel()
                    .Spacing(2)
                    .Children(
                        new TextBlock()
                            .Text(title)
                            .FontSize(12)
                            .FontWeight(FontWeight.SemiBold)
                            .Foreground("#F3F4F6"),
                        new TextBlock()
                            .Text(message)
                            .FontSize(11)
                            .Foreground("#9CA3AF")
                            .TextWrapping(TextWrapping.Wrap)));

        _notificationsToastPanel.Children.Add(card);

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.5) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            _notificationsToastPanel.Children.Remove(card);
        };
        timer.Start();
    }

    private void SetVirtualKeyboardVisible(bool visible, bool manual)
    {
        if (manual)
            _keyboardManualToggle = visible;

        _virtualKeyboard.IsVisible = visible;
        _bottomShelf.SetKeyboardOpen(visible);

        if (visible)
            _activeView?.Focus();
    }

    private void OnTextInputActiveChanged(bool active)
    {
        if (active)
            SetVirtualKeyboardVisible(true, manual: false);
        else if (!_keyboardManualToggle)
            SetVirtualKeyboardVisible(false, manual: false);
    }

    private void UpdateClockAndPower()
    {
        var now = DateTime.Now;
        var inv = CultureInfo.InvariantCulture;
        _bottomShelf.SetDateTime(now.ToString("MMM d, H:mm", inv));
        _quickSettingsPopup.UpdateClockAndPower(now.ToString("ddd, MMM d", inv), Desktop.readPowerStatus());
    }

    private void UpdatePopupChrome()
    {
        _launcherPopup.IsVisible = _launcherOpen;
        _quickSettingsPopup.IsVisible = _quickSettingsOpen;
        _recentsOverlay.IsVisible = _recentsOpen;
        _wifiSettingsOverlay.IsVisible = _wifiSettingsOpen;
        _popupBackdrop.IsVisible = _launcherOpen || _quickSettingsOpen || _recentsOpen || _wifiSettingsOpen;

        _bottomShelf.SetLauncherOpen(_launcherOpen);
        _bottomShelf.SetQuickSettingsOpen(_quickSettingsOpen);

        if (!_recentsOpen)
            _recentsOverlay.Clear();
    }

    private void CloseAllPopups()
    {
        _launcherOpen = false;
        _quickSettingsOpen = false;
        _recentsOpen = false;
        _wifiSettingsOpen = false;
        UpdatePopupChrome();
    }

    private void OnStageSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        var w = (int)e.NewSize.Width;
        var h = (int)e.NewSize.Height;
        if (w > 0 && h > 0)
            _compositor.UpdateViewport(w, h);
    }

    private void OnShellKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && (_launcherOpen || _quickSettingsOpen || _recentsOpen || _wifiSettingsOpen))
        {
            CloseAllPopups();
            e.Handled = true;
        }
    }

    private void ToggleLauncher()
    {
        _launcherOpen = !_launcherOpen;
        if (_launcherOpen)
        {
            _quickSettingsOpen = false;
            _recentsOpen = false;
            _wifiSettingsOpen = false;
            _launcherPopup.Refresh();
        }
        UpdatePopupChrome();
    }

    private void ToggleQuickSettings()
    {
        _quickSettingsOpen = !_quickSettingsOpen;
        if (_quickSettingsOpen)
        {
            _launcherOpen = false;
            _recentsOpen = false;
            _wifiSettingsOpen = false;
            UpdateClockAndPower();
            _quickSettingsPopup.UpdateOpenAppsCount(_openViews.Count);
            _ = _quickSettingsPopup.RefreshSystemStatusAsync();
        }
        UpdatePopupChrome();
    }

    private void ToggleRecents()
    {
        _recentsOpen = !_recentsOpen;
        if (_recentsOpen)
        {
            _launcherOpen = false;
            _quickSettingsOpen = false;
            _wifiSettingsOpen = false;
            _recentsOverlay.Rebuild(_openViews, _activeView, _allApps, MatchesApp, GetToplevelLabel);
        }
        UpdatePopupChrome();
    }

    private void OpenWifiSettings()
    {
        _launcherOpen = false;
        _quickSettingsOpen = false;
        _recentsOpen = false;
        _wifiSettingsOpen = true;
        UpdatePopupChrome();
        _ = _wifiSettingsOverlay.RefreshAsync();
    }

    private static void ExitShell()
    {
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.Shutdown();
        else
            Environment.Exit(0);
    }

    private void LaunchAppAndDismiss(string fileName, string? args)
    {
        CloseAllPopups();
        _compositor.LaunchApp(fileName, args);
    }

    private void RebuildShelfApps()
        => _bottomShelf.RebuildApps(_pinnedApps, _openViews, _activeView, _allApps, MatchesApp, GetToplevelLabel);

    private static bool MatchesApp(XdgToplevelState toplevel, Desktop.DesktopAppEntry app)
    {
        var appId = toplevel.AppId;
        if (string.IsNullOrWhiteSpace(appId))
            return false;

        return appId.Equals(app.Id, StringComparison.OrdinalIgnoreCase) ||
               appId.Contains(app.Id, StringComparison.OrdinalIgnoreCase) ||
               appId.Equals(Path.GetFileName(app.ExecFile), StringComparison.OrdinalIgnoreCase);
    }

    private static string GetToplevelLabel(XdgToplevelState toplevel)
    {
        if (!string.IsNullOrWhiteSpace(toplevel.Title))
            return toplevel.Title;
        if (!string.IsNullOrWhiteSpace(toplevel.AppId))
            return toplevel.AppId;
        return "Wayland App";
    }

    private void OnToplevelMapped(XdgToplevelState toplevel)
    {
        var view = new WaylandSurfaceView(toplevel, _compositor);
        _openViews.Add(view);
        ShowApp(view);
        _quickSettingsPopup.UpdateOpenAppsCount(_openViews.Count);
        RebuildShelfApps();
        if (_recentsOpen)
            _recentsOverlay.Rebuild(_openViews, _activeView, _allApps, MatchesApp, GetToplevelLabel);

        ShowNotification("App opened", GetToplevelLabel(toplevel));
    }

    private void OnToplevelUnmapped(XdgToplevelState toplevel)
    {
        var view = _openViews.FirstOrDefault(v => ReferenceEquals(v.Toplevel, toplevel));
        if (view == null)
            return;

        _openViews.Remove(view);
        view.Stop();

        if (ReferenceEquals(_activeView, view))
        {
            _appHost.Child = null;
            _activeView = null;

            if (_openViews.Count > 0)
                ShowApp(_openViews[^1]);
            else
                ShowDesktop();
        }

        _quickSettingsPopup.UpdateOpenAppsCount(_openViews.Count);
        RebuildShelfApps();
        if (_recentsOpen)
            _recentsOverlay.Rebuild(_openViews, _activeView, _allApps, MatchesApp, GetToplevelLabel);
    }

    private void OnToplevelTitleChanged(XdgToplevelState toplevel)
    {
        RebuildShelfApps();
        if (_recentsOpen)
            _recentsOverlay.Rebuild(_openViews, _activeView, _allApps, MatchesApp, GetToplevelLabel);
    }

    private void ToggleOrActivateView(WaylandSurfaceView view)
    {
        if (ReferenceEquals(_activeView, view) && !_launcherOpen && !_quickSettingsOpen && !_recentsOpen && !_wifiSettingsOpen)
        {
            ShowDesktop();
            return;
        }
        ShowApp(view);
    }

    private void ShowApp(WaylandSurfaceView view)
    {
        if (_activeView != null && !ReferenceEquals(_activeView, view))
            _activeView.Deactivate();

        CloseAllPopups();

        _activeView = view;
        _appHost.Child = view;
        _appHost.IsVisible = true;
        view.Activate();

        RebuildShelfApps();
    }

    private void ShowDesktop()
    {
        if (_activeView != null)
        {
            _activeView.Deactivate();
            _activeView = null;
        }

        _appHost.Child = null;
        _appHost.IsVisible = false;
        RebuildShelfApps();
    }
}
