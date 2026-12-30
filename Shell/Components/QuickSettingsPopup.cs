using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Media;

namespace AvaloniaHelloWorld.Shell.Components;

public sealed class QuickSettingsPopup : UserControl
{
    private static readonly SolidColorBrush ActiveTileBg = new(Color.Parse("#8AB4F8"));
    private static readonly SolidColorBrush InactiveTileBg = new(Color.Parse("#2D3342"));
    private static readonly SolidColorBrush ActiveTileFg = new(Color.Parse("#111318"));
    private static readonly SolidColorBrush InactiveTileFg = new(Color.Parse("#E5E7EB"));

    private TextBlock _userInitialText = null!;
    private PathIcon _collapseChevronIcon = null!;
    private UniformGrid _quickTilesGrid = null!;
    private Button _wifiTileButton = null!;
    private PathIcon _wifiTileIcon = null!;
    private TextBlock _wifiTitleText = null!;
    private TextBlock _wifiSubtitleText = null!;
    private Button _bluetoothTileButton = null!;
    private PathIcon _bluetoothTileIcon = null!;
    private TextBlock _bluetoothSubtitleText = null!;
    private TextBlock _waylandSocketSubtitle = null!;
    private Button _notificationsTileButton = null!;
    private PathIcon _notificationsTileIcon = null!;
    private TextBlock _notificationsSubtitleText = null!;
    private TextBlock _openAppsSubtitleText = null!;
    private TextBlock _displayModeSubtitleText = null!;
    private Button _nightLightTileButton = null!;
    private PathIcon _nightLightTileIcon = null!;
    private TextBlock _nightLightSubtitleText = null!;
    private Button _darkThemeTileButton = null!;
    private PathIcon _darkThemeTileIcon = null!;
    private TextBlock _darkThemeSubtitleText = null!;
    private Button _volumeMuteButton = null!;
    private PathIcon _volumeIcon = null!;
    private Slider _volumeSlider = null!;
    private Slider _brightnessSlider = null!;
    private TextBlock _quickDateText = null!;
    private TextBlock _quickPowerText = null!;

    private bool _tilesCollapsed;
    private bool _wifiOn = true;
    private bool _bluetoothOn = true;
    private bool _notificationsMuted;
    private bool _nightLightOn;
    private bool _darkThemeOn = true;
    private bool _volumeMuted;
    private bool _syncingSystemState;
    private double _lastVolume = 70;
    private int _openAppsCount;

    public bool NotificationsMuted => _notificationsMuted;

    public event Action? ExitRequested;
    public event Action? ShowDesktopRequested;
    public event Action? OverviewRequested;
    public event Action? WifiSettingsRequested;
    public event Action<bool>? WifiStateChanged;
    public event Action<bool>? NightLightChanged;
    public event Action<bool>? DarkThemeChanged;
    public event Action<double>? BrightnessOverlayChanged;
    public event Action<string, string>? NotificationRequested;

    public QuickSettingsPopup()
    {
        this.Width(344)
            .Content(
                BuildCard(
                    new StackPanel()
                        .Spacing(16)
                        .Children(
                            BuildHeader(),
                            BuildTilesGrid(),
                            BuildSlidersSection(),
                            BuildFooter())));
    }

    private static Border BuildCard(Control child) =>
        new Border()
            .CornerRadius(18)
            .Background("#CC1C202B")
            .BorderBrush("#44FFFFFF")
            .BorderThickness(1)
            .BoxShadow(BoxShadows.Parse("0 16 40 0 #99000000"))
            .Padding(16, 14, 16, 14)
            .Child(child);

    private Grid BuildHeader() =>
        new Grid()
            .Cols("Auto,Auto,*,Auto,Auto,Auto,Auto")
            .ColumnSpacing(6)
            .Children(
                BuildAvatar(),
                BuildSignOutButton(),
                BuildHeaderIconButton(3, ShellIcons.PowerIconData, "Power off / Exit", () => ExitRequested?.Invoke()),
                BuildHeaderIconButton(4, ShellIcons.LockIconData, "Show desktop", () => ShowDesktopRequested?.Invoke()),
                BuildHeaderIconButton(5, ShellIcons.GearIconData, "Open apps overview", () => OverviewRequested?.Invoke()),
                BuildCollapseButton());

    private Border BuildAvatar() =>
        new Border()
            .Col(0)
            .Width(32)
            .Height(32)
            .CornerRadius(16)
            .Background("#8AB4F8")
            .VerticalAlignment(VerticalAlignment.Center)
            .Child(
                new TextBlock()
                    .Ref(out _userInitialText)
                    .Text("U")
                    .FontSize(13)
                    .FontWeight(FontWeight.SemiBold)
                    .Foreground("#111318")
                    .HorizontalAlignment(HorizontalAlignment.Center)
                    .VerticalAlignment(VerticalAlignment.Center));

    private Button BuildSignOutButton() =>
        new Button()
            .Col(1)
            .Content("Sign out")
            .FontSize(12)
            .Foreground("#E5E7EB")
            .Background("#2B3140")
            .CornerRadius(16)
            .Padding(12, 6)
            .VerticalAlignment(VerticalAlignment.Center)
            .OnClick(_ => ExitRequested?.Invoke());

    private Button BuildCollapseButton() =>
        new Button()
            .Col(6)
            .Width(28)
            .Height(28)
            .CornerRadius(14)
            .Background(Brushes.Transparent)
            .Padding(0)
            .Tip("Collapse toggles")
            .HorizontalContentAlignment(HorizontalAlignment.Center)
            .VerticalContentAlignment(VerticalAlignment.Center)
            .OnClick(_ => ToggleTilesCollapse())
            .Content(
                new PathIcon()
                    .Ref(out _collapseChevronIcon)
                    .Data(Geometry.Parse(ShellIcons.ChevronDownData))
                    .Width(15)
                    .Height(15)
                    .Foreground("#D1D5DB"));

    private UniformGrid BuildTilesGrid() =>
        new UniformGrid()
            .Ref(out _quickTilesGrid)
            .Columns(3)
            .RowSpacing(16)
            .ColumnSpacing(4)
            .Children(
                BuildWifiTile(out _wifiTileButton, out _wifiTileIcon, out _wifiTitleText, out _wifiSubtitleText),
                BuildQuickTile(ShellIcons.BluetoothIconData, "Bluetooth ▾", "On", ActiveTileBg, ActiveTileFg,
                    out _bluetoothTileButton, out _bluetoothTileIcon, out _bluetoothSubtitleText,
                    () => { _ = OnBluetoothTileClickAsync(); }),
                BuildStaticQuickTile(ShellIcons.DisplayIconData, "Wayland", "wayland-kiosk-0",
                    out _waylandSocketSubtitle, () => OverviewRequested?.Invoke()),
                BuildQuickTile(ShellIcons.DndIconData, "Notifications", "Allowed", ActiveTileBg, ActiveTileFg,
                    out _notificationsTileButton, out _notificationsTileIcon, out _notificationsSubtitleText,
                    () => { _notificationsMuted = !_notificationsMuted; ApplyNotificationsTileVisual(); }),
                BuildStaticQuickTile(ShellIcons.OverviewIconData, "Open apps", "0 running",
                    out _openAppsSubtitleText, () => OverviewRequested?.Invoke()),
                BuildStaticQuickTile(ShellIcons.SunIconData, "Display", "Nested",
                    out _displayModeSubtitleText, () => ShowDesktopRequested?.Invoke()),
                BuildQuickTile(ShellIcons.NightLightIconData, "Night Light", "Off", InactiveTileBg, InactiveTileFg,
                    out _nightLightTileButton, out _nightLightTileIcon, out _nightLightSubtitleText,
                    ToggleNightLight),
                BuildQuickTile(ShellIcons.ContrastIconData, "Dark theme", "On", ActiveTileBg, ActiveTileFg,
                    out _darkThemeTileButton, out _darkThemeTileIcon, out _darkThemeSubtitleText,
                    ToggleDarkTheme));

    private StackPanel BuildSlidersSection() =>
        new StackPanel()
            .Spacing(10)
            .Margin(0, 2, 0, 0)
            .Children(
                BuildVolumeRow(),
                BuildBrightnessRow());

    private Grid BuildVolumeRow() =>
        new Grid()
            .Cols("Auto,*,Auto")
            .ColumnSpacing(10)
            .Children(
                new Button()
                    .Ref(out _volumeMuteButton)
                    .Width(32)
                    .Height(32)
                    .CornerRadius(16)
                    .Background("#8AB4F8")
                    .Padding(0)
                    .HorizontalContentAlignment(HorizontalAlignment.Center)
                    .VerticalContentAlignment(VerticalAlignment.Center)
                    .OnClick(_ => { var t = OnVolumeMuteClickAsync(); })
                    .Content(
                        new PathIcon()
                            .Ref(out _volumeIcon)
                            .Data(Geometry.Parse(ShellIcons.VolumeIconData))
                            .Width(16)
                            .Height(16)
                            .Foreground("#111318")),
                new Slider()
                    .Col(1)
                    .Ref(out _volumeSlider)
                    .Classes("chromeos-slider")
                    .Minimum(0)
                    .Maximum(100)
                    .Value(70)
                    .OnValueChanged(e => OnVolumeChanged(e.NewValue)),
                new Button()
                    .Col(2)
                    .Width(28)
                    .Height(28)
                    .CornerRadius(14)
                    .Background("#2B3140")
                    .Padding(0)
                    .HorizontalContentAlignment(HorizontalAlignment.Center)
                    .VerticalContentAlignment(VerticalAlignment.Center)
                    .Content(
                        new PathIcon()
                            .Data(Geometry.Parse(ShellIcons.ChevronRightData))
                            .Width(14)
                            .Height(14)
                            .Foreground("#E5E7EB")));

    private Grid BuildBrightnessRow() =>
        new Grid()
            .Cols("Auto,*")
            .ColumnSpacing(10)
            .Children(
                new Border()
                    .Width(32)
                    .Height(32)
                    .CornerRadius(16)
                    .Background(Brushes.Transparent)
                    .Child(
                        new PathIcon()
                            .Data(Geometry.Parse(ShellIcons.SunIconData))
                            .Width(17)
                            .Height(17)
                            .Foreground("#E5E7EB")),
                new Slider()
                    .Col(1)
                    .Ref(out _brightnessSlider)
                    .Classes("chromeos-slider")
                    .Minimum(35)
                    .Maximum(100)
                    .Value(100)
                    .OnValueChanged(e => OnBrightnessChanged(e.NewValue)));

    private Grid BuildFooter() =>
        new Grid()
            .Cols("Auto,Auto,*,Auto")
            .Margin(2, 2, 2, 0)
            .Children(
                new TextBlock()
                    .Col(0)
                    .Ref(out _quickDateText)
                    .Text("Tue, Dec 22")
                    .FontSize(11.5)
                    .Foreground("#D1D5DB")
                    .VerticalAlignment(VerticalAlignment.Center),
                new Border()
                    .Col(1)
                    .Width(1)
                    .Height(12)
                    .Background("#3A4252")
                    .Margin(10, 0)
                    .VerticalAlignment(VerticalAlignment.Center),
                new TextBlock()
                    .Col(2)
                    .Ref(out _quickPowerText)
                    .Text("AC")
                    .FontSize(11.5)
                    .Foreground("#9CA3AF")
                    .VerticalAlignment(VerticalAlignment.Center));

    private StackPanel BuildWifiTile(
        out Button button,
        out PathIcon icon,
        out TextBlock titleText,
        out TextBlock subtitleText) =>
        new StackPanel()
            .Spacing(6)
            .HorizontalAlignment(HorizontalAlignment.Center)
            .Children(
                new Button()
                    .Ref(out button)
                    .Width(44)
                    .Height(44)
                    .CornerRadius(22)
                    .Background(ActiveTileBg)
                    .Padding(0)
                    .HorizontalAlignment(HorizontalAlignment.Center)
                    .HorizontalContentAlignment(HorizontalAlignment.Center)
                    .VerticalContentAlignment(VerticalAlignment.Center)
                    .OnClick(_ => { var t = OnWifiTileClickAsync(); })
                    .Content(
                        new PathIcon()
                            .Ref(out icon)
                            .Data(Geometry.Parse(ShellIcons.WifiIconData))
                            .Width(18)
                            .Height(18)
                            .Foreground(ActiveTileFg)),
                new Button()
                    .Background(Brushes.Transparent)
                    .Padding(4, 2)
                    .CornerRadius(8)
                    .HorizontalAlignment(HorizontalAlignment.Center)
                    .Tip("Open Wi-Fi Settings")
                    .OnClick(_ => WifiSettingsRequested?.Invoke())
                    .Content(
                        new StackPanel()
                            .HorizontalAlignment(HorizontalAlignment.Center)
                            .Spacing(1)
                            .Children(
                                new TextBlock()
                                    .Ref(out titleText)
                                    .Text("Wi-Fi ▾")
                                    .FontSize(11.5)
                                    .Foreground("#E5E7EB")
                                    .HorizontalAlignment(HorizontalAlignment.Center)
                                    .TextTrimming(TextTrimming.CharacterEllipsis)
                                    .MaxWidth(92),
                                new TextBlock()
                                    .Ref(out subtitleText)
                                    .Text("Connected")
                                    .FontSize(10.5)
                                    .Foreground("#9CA3AF")
                                    .HorizontalAlignment(HorizontalAlignment.Center))));

    private static StackPanel BuildQuickTile(
        string iconData,
        string title,
        string subtitle,
        IBrush bg,
        IBrush fg,
        out Button button,
        out PathIcon icon,
        out TextBlock subtitleText,
        Action onClick) =>
        new StackPanel()
            .Spacing(6)
            .HorizontalAlignment(HorizontalAlignment.Center)
            .Children(
                new Button()
                    .Ref(out button)
                    .Width(44)
                    .Height(44)
                    .CornerRadius(22)
                    .Background(bg)
                    .Padding(0)
                    .HorizontalAlignment(HorizontalAlignment.Center)
                    .HorizontalContentAlignment(HorizontalAlignment.Center)
                    .VerticalContentAlignment(VerticalAlignment.Center)
                    .OnClick(_ => onClick())
                    .Content(
                        new PathIcon()
                            .Ref(out icon)
                            .Data(Geometry.Parse(iconData))
                            .Width(18)
                            .Height(18)
                            .Foreground(fg)),
                new StackPanel()
                    .HorizontalAlignment(HorizontalAlignment.Center)
                    .Spacing(1)
                    .Children(
                        new TextBlock()
                            .Text(title)
                            .FontSize(11.5)
                            .Foreground("#E5E7EB")
                            .HorizontalAlignment(HorizontalAlignment.Center),
                        new TextBlock()
                            .Ref(out subtitleText)
                            .Text(subtitle)
                            .FontSize(10.5)
                            .Foreground("#9CA3AF")
                            .HorizontalAlignment(HorizontalAlignment.Center)));

    private static StackPanel BuildStaticQuickTile(
        string iconData,
        string title,
        string subtitle,
        out TextBlock subtitleText,
        Action onClick) =>
        new StackPanel()
            .Spacing(6)
            .HorizontalAlignment(HorizontalAlignment.Center)
            .Children(
                new Button()
                    .Width(44)
                    .Height(44)
                    .CornerRadius(22)
                    .Background(InactiveTileBg)
                    .Padding(0)
                    .HorizontalAlignment(HorizontalAlignment.Center)
                    .HorizontalContentAlignment(HorizontalAlignment.Center)
                    .VerticalContentAlignment(VerticalAlignment.Center)
                    .OnClick(_ => onClick())
                    .Content(
                        new PathIcon()
                            .Data(Geometry.Parse(iconData))
                            .Width(18)
                            .Height(18)
                            .Foreground(InactiveTileFg)),
                new StackPanel()
                    .HorizontalAlignment(HorizontalAlignment.Center)
                    .Spacing(1)
                    .Children(
                        new TextBlock()
                            .Text(title)
                            .FontSize(11.5)
                            .Foreground("#E5E7EB")
                            .HorizontalAlignment(HorizontalAlignment.Center),
                        new TextBlock()
                            .Ref(out subtitleText)
                            .Text(subtitle)
                            .FontSize(10)
                            .Foreground("#9CA3AF")
                            .HorizontalAlignment(HorizontalAlignment.Center)
                            .TextTrimming(TextTrimming.CharacterEllipsis)
                            .MaxWidth(92)));

    private static Button BuildHeaderIconButton(int col, string iconData, string tooltip, Action onClick) =>
        new Button()
            .Col(col)
            .Width(32)
            .Height(32)
            .CornerRadius(16)
            .Background("#2B3140")
            .Padding(0)
            .Tip(tooltip)
            .HorizontalContentAlignment(HorizontalAlignment.Center)
            .VerticalContentAlignment(VerticalAlignment.Center)
            .OnClick(_ => onClick())
            .Content(
                new PathIcon()
                    .Data(Geometry.Parse(iconData))
                    .Width(15)
                    .Height(15)
                    .Foreground("#E5E7EB"));

    public void Configure(string userInitial, string socketName, string displayMode)
    {
        _userInitialText.Text = userInitial;
        _waylandSocketSubtitle.Text = socketName;
        _displayModeSubtitleText.Text = displayMode;
    }

    public void UpdateClockAndPower(string dateText, string powerText)
    {
        _quickDateText.Text = dateText;
        _quickPowerText.Text = powerText;
    }

    public void UpdateOpenAppsCount(int count)
    {
        _openAppsCount = count;
        _openAppsSubtitleText.Text = count == 1 ? "1 running" : $"{count} running";
        _notificationsSubtitleText.Text = _notificationsMuted ? $"Off for {count} apps" : "Allowed";
    }

    public async Task RefreshSystemStatusAsync()
    {
        var wifiTask = SystemServices.getWifiStatusAsync();
        var btTask = SystemServices.getBluetoothEnabledAsync();
        var audioTask = SystemServices.getAudioStatusAsync();
        var backlightTask = SystemServices.tryReadBacklightPercentAsync();

        await Task.WhenAll(wifiTask, btTask, audioTask, backlightTask);

        var wifi = wifiTask.Result;
        var bt = btTask.Result;
        var audio = audioTask.Result;
        var backlight = backlightTask.Result;

        _syncingSystemState = true;
        try
        {
            _wifiOn = wifi.Enabled;
            _wifiTileButton.Background = _wifiOn ? ActiveTileBg : InactiveTileBg;
            _wifiTileIcon.Foreground = _wifiOn ? ActiveTileFg : InactiveTileFg;
            _wifiTitleText.Text = $"{wifi.Ssid} ▾";
            _wifiSubtitleText.Text = wifi.SignalLabel;
            WifiStateChanged?.Invoke(_wifiOn);

            if (bt != null)
            {
                _bluetoothOn = bt.Value;
                _bluetoothTileButton.Background = _bluetoothOn ? ActiveTileBg : InactiveTileBg;
                _bluetoothTileIcon.Foreground = _bluetoothOn ? ActiveTileFg : InactiveTileFg;
                _bluetoothSubtitleText.Text = _bluetoothOn ? "On" : "Off";
            }

            if (audio != null)
            {
                _volumeMuted = audio.Value.Muted;
                _volumeSlider.Value = _volumeMuted ? 0 : audio.Value.Percent;
                if (audio.Value.Percent > 0)
                    _lastVolume = audio.Value.Percent;
                _volumeMuteButton.Background = _volumeMuted ? InactiveTileBg : ActiveTileBg;
                _volumeIcon.Foreground = _volumeMuted ? InactiveTileFg : ActiveTileFg;
            }

            if (backlight != null)
                _brightnessSlider.Value = Math.Max(35, backlight.Value);
        }
        finally
        {
            _syncingSystemState = false;
        }
    }

    private void ApplyNotificationsTileVisual()
    {
        _notificationsTileButton.Background = _notificationsMuted ? InactiveTileBg : ActiveTileBg;
        _notificationsTileIcon.Foreground = _notificationsMuted ? InactiveTileFg : ActiveTileFg;
        UpdateOpenAppsCount(_openAppsCount);
    }

    private void ToggleTilesCollapse()
    {
        _tilesCollapsed = !_tilesCollapsed;
        _quickTilesGrid.IsVisible = !_tilesCollapsed;
        _collapseChevronIcon.Data = Geometry.Parse(_tilesCollapsed ? ShellIcons.ChevronUpData : ShellIcons.ChevronDownData);
    }

    private async Task OnWifiTileClickAsync()
    {
        var target = !_wifiOn;
        _wifiOn = target;
        _wifiTileButton.Background = _wifiOn ? ActiveTileBg : InactiveTileBg;
        _wifiTileIcon.Foreground = _wifiOn ? ActiveTileFg : InactiveTileFg;
        _wifiSubtitleText.Text = _wifiOn ? "Connecting..." : "Off";
        WifiStateChanged?.Invoke(_wifiOn);

        await SystemServices.setWifiEnabledAsync(target);
        NotificationRequested?.Invoke("Wi-Fi", target ? "Wi-Fi turned on" : "Wi-Fi turned off");
        await RefreshSystemStatusAsync();
    }

    private async Task OnBluetoothTileClickAsync()
    {
        var target = !_bluetoothOn;
        _bluetoothOn = target;
        _bluetoothTileButton.Background = _bluetoothOn ? ActiveTileBg : InactiveTileBg;
        _bluetoothTileIcon.Foreground = _bluetoothOn ? ActiveTileFg : InactiveTileFg;
        _bluetoothSubtitleText.Text = _bluetoothOn ? "On" : "Off";

        await SystemServices.setBluetoothEnabledAsync(target);
        NotificationRequested?.Invoke("Bluetooth", target ? "Bluetooth turned on" : "Bluetooth turned off");
    }

    private void ToggleNightLight()
    {
        _nightLightOn = !_nightLightOn;
        _nightLightTileButton.Background = _nightLightOn ? ActiveTileBg : InactiveTileBg;
        _nightLightTileIcon.Foreground = _nightLightOn ? ActiveTileFg : InactiveTileFg;
        _nightLightSubtitleText.Text = _nightLightOn ? "On" : "Off";
        NightLightChanged?.Invoke(_nightLightOn);
    }

    private void ToggleDarkTheme()
    {
        _darkThemeOn = !_darkThemeOn;
        _darkThemeTileButton.Background = _darkThemeOn ? ActiveTileBg : InactiveTileBg;
        _darkThemeTileIcon.Foreground = _darkThemeOn ? ActiveTileFg : InactiveTileFg;
        _darkThemeSubtitleText.Text = _darkThemeOn ? "On" : "Off";
        DarkThemeChanged?.Invoke(_darkThemeOn);
    }

    private async Task OnVolumeMuteClickAsync()
    {
        _volumeMuted = !_volumeMuted;
        _syncingSystemState = true;
        try
        {
            if (_volumeMuted)
            {
                _lastVolume = _volumeSlider.Value > 0 ? _volumeSlider.Value : _lastVolume;
                _volumeSlider.Value = 0;
                _volumeMuteButton.Background = InactiveTileBg;
                _volumeIcon.Foreground = InactiveTileFg;
            }
            else
            {
                _volumeSlider.Value = _lastVolume > 0 ? _lastVolume : 50;
                _volumeMuteButton.Background = ActiveTileBg;
                _volumeIcon.Foreground = ActiveTileFg;
            }
        }
        finally
        {
            _syncingSystemState = false;
        }

        await SystemServices.toggleMuteAsync();
    }

    private void OnVolumeChanged(double newValue)
    {
        if (_syncingSystemState)
            return;

        if (newValue > 0)
        {
            _lastVolume = newValue;
            _volumeMuted = false;
            _volumeMuteButton.Background = ActiveTileBg;
            _volumeIcon.Foreground = ActiveTileFg;
        }

        _ = SystemServices.setVolumeAsync(newValue);
    }

    private async void OnBrightnessChanged(double newValue)
    {
        if (_syncingSystemState)
            return;

        if (await SystemServices.trySetBacklightPercentAsync(newValue))
            BrightnessOverlayChanged?.Invoke(0);
        else
            BrightnessOverlayChanged?.Invoke(Math.Clamp((100.0 - newValue) / 100.0, 0.0, 0.65));
    }
}
