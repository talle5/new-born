using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Media;

namespace AvaloniaHelloWorld.Shell;

public sealed class WifiSettingsView : UserControl
{
    private sealed record NetworkRow(string Ssid, string Bssid, int Frequency, int Signal, string SignalLabel, string Security, bool Connected);

    private TextBlock _sourceSubtitleText = null!;
    private Button _refreshButton = null!;
    private TextBlock _radioStatusText = null!;
    private ComboBox _interfaceComboBox = null!;
    private ToggleSwitch _wifiToggleSwitch = null!;
    private StackPanel _networksPanel = null!;
    private TextBlock _footerStatusText = null!;

    private List<SystemServices.WifiInterface> _interfaces = [];
    private int _selectedIfIndex = 3;
    private string? _expandedSsid;
    private bool _syncingToggle;
    private bool _syncingInterface;
    private bool _loading;

    public event Action? CloseRequested;
    public event Action? WifiStateChanged;

    public WifiSettingsView()
    {
        this.Width(620)
            .Height(520)
            .Content(
                BuildCard(
                    new Grid()
                        .Rows("58,Auto,*,Auto")
                        .Children(
                            BuildHeader(),
                            BuildRadioCard(),
                            BuildNetworksScroll(),
                            BuildFooter())));
    }

    private static Border BuildCard(Control child) =>
        new Border()
            .CornerRadius(18)
            .Background("#D61C202B")
            .BorderBrush("#44FFFFFF")
            .BorderThickness(1)
            .BoxShadow(BoxShadows.Parse("0 16 40 0 #99000000"))
            .ClipToBounds(true)
            .Child(child);

    private Border BuildHeader() =>
        new Border()
            .Row(0)
            .Background("#171B24")
            .BorderBrush("#262C38")
            .BorderThickness(0, 0, 0, 1)
            .Padding(18, 0)
            .Child(
                new Grid()
                    .Cols("Auto,*,Auto,Auto")
                    .ColumnSpacing(10)
                    .Children(
                        BuildWifiIconBadge(34, "#252B39", "#8AB4F8"),
                        BuildHeaderTitle(),
                        BuildScanButton(),
                        BuildCloseButton()));

    private static Border BuildWifiIconBadge(double size, string bgHex, string fgHex) =>
        new Border()
            .Width(size)
            .Height(size)
            .CornerRadius(size / 2.0)
            .Background(bgHex)
            .VerticalAlignment(VerticalAlignment.Center)
            .Child(
                new PathIcon()
                    .Data(Geometry.Parse(ShellIcons.WifiIconData))
                    .Width(size * 0.48)
                    .Height(size * 0.48)
                    .Foreground(fgHex));

    private StackPanel BuildHeaderTitle() =>
        new StackPanel()
            .Col(1)
            .VerticalAlignment(VerticalAlignment.Center)
            .Spacing(1)
            .Children(
                new TextBlock()
                    .Text("Wi-Fi Settings")
                    .FontSize(15)
                    .FontWeight(FontWeight.SemiBold)
                    .Foreground("#F3F4F6"),
                new TextBlock()
                    .Ref(out _sourceSubtitleText)
                    .Text("wifid.sock")
                    .FontSize(11)
                    .Foreground("#9CA3AF"));

    private Button BuildScanButton() =>
        new Button()
            .Col(2)
            .Ref(out _refreshButton)
            .Content("Scan")
            .FontSize(12)
            .Padding(14, 6)
            .CornerRadius(14)
            .Background("#2B3140")
            .Foreground("#E5E7EB")
            .OnClick(async _ => await RefreshAsync());

    private Button BuildCloseButton() =>
        new Button()
            .Col(3)
            .Content("✕")
            .Width(30)
            .Height(30)
            .Padding(0)
            .CornerRadius(15)
            .Background(Brushes.Transparent)
            .Foreground("#D1D5DB")
            .HorizontalContentAlignment(HorizontalAlignment.Center)
            .VerticalContentAlignment(VerticalAlignment.Center)
            .OnClick(_ => CloseRequested?.Invoke());

    private Border BuildRadioCard() =>
        new Border()
            .Row(1)
            .Margin(16, 14, 16, 8)
            .Padding(14, 12)
            .CornerRadius(14)
            .Background("#232836")
            .BorderBrush("#2E3545")
            .BorderThickness(1)
            .Child(
                new Grid()
                    .Cols("*,Auto,Auto")
                    .ColumnSpacing(14)
                    .Children(
                        new StackPanel()
                            .VerticalAlignment(VerticalAlignment.Center)
                            .Spacing(2)
                            .Children(
                                new TextBlock()
                                    .Text("Wi-Fi")
                                    .FontSize(13.5)
                                    .FontWeight(FontWeight.Medium)
                                    .Foreground("#F3F4F6"),
                                new TextBlock()
                                    .Ref(out _radioStatusText)
                                    .Text("Checking status...")
                                    .FontSize(11.5)
                                    .Foreground("#9CA3AF")),
                        new ComboBox()
                            .Col(1)
                            .Ref(out _interfaceComboBox)
                            .MinWidth(130)
                            .VerticalAlignment(VerticalAlignment.Center)
                            .IsVisible(false)
                            .OnSelectionChanged(async _ => await OnInterfaceSelectionChangedAsync()),
                        new ToggleSwitch()
                            .Col(2)
                            .Ref(out _wifiToggleSwitch)
                            .OnContent("On")
                            .OffContent("Off")
                            .VerticalAlignment(VerticalAlignment.Center)
                            .OnIsCheckedChanged(async _ => await OnWifiToggleChangedAsync())));

    private ScrollViewer BuildNetworksScroll() =>
        new ScrollViewer()
            .Row(2)
            .Padding(16, 4, 16, 12)
            .HorizontalScrollBarVisibility(ScrollBarVisibility.Disabled)
            .VerticalScrollBarVisibility(ScrollBarVisibility.Auto)
            .Content(
                new StackPanel()
                    .Ref(out _networksPanel)
                    .Spacing(8));

    private Border BuildFooter() =>
        new Border()
            .Row(3)
            .Background("#171B24")
            .BorderBrush("#262C38")
            .BorderThickness(0, 1, 0, 0)
            .Padding(16, 9)
            .Child(
                new TextBlock()
                    .Ref(out _footerStatusText)
                    .Text("Ready")
                    .FontSize(11.5)
                    .Foreground("#9CA3AF")
                    .TextTrimming(TextTrimming.CharacterEllipsis));

    private Border BuildNetworkCard(NetworkRow net, List<NetworkRow> allRows)
    {
        var displaySsid = string.IsNullOrWhiteSpace(net.Ssid) ? "(Hidden network)" : net.Ssid;
        var isExpanded = _expandedSsid == displaySsid;
        var isOpen = net.Security.Equals("Open", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(net.Security);

        var stack = new StackPanel().Spacing(10);
        stack.Children.Add(BuildNetworkHeader(net, displaySsid));
        if (isExpanded)
            stack.Children.Add(net.Connected ? BuildDisconnectRow(displaySsid) : BuildConnectRow(net.Ssid, isOpen));

        var card = new Border()
            .CornerRadius(12)
            .Background(net.Connected ? "#222C3E" : "#1F2430")
            .BorderBrush(net.Connected ? "#8AB4F8" : "#2D3444")
            .BorderThickness(1)
            .Padding(12, 10)
            .Child(stack);

        card.PointerPressed += (_, _) =>
        {
            _expandedSsid = _expandedSsid == displaySsid ? null : displaySsid;
            RenderNetworks(allRows);
        };

        return card;
    }

    private static Grid BuildNetworkHeader(NetworkRow net, string displaySsid)
    {
        var signalText = net.Signal < 0 ? $"{net.Signal} dBm" : $"{net.Signal}%";
        var bandText = net.Frequency >= 5000 ? "5 GHz" : net.Frequency >= 2400 ? "2.4 GHz" : string.Empty;
        var subtitle = string.IsNullOrEmpty(bandText)
            ? $"{net.Security} · {net.SignalLabel} ({signalText})"
            : $"{bandText} · {net.SignalLabel} ({signalText})";

        var header = new Grid()
            .Cols("Auto,*,Auto")
            .ColumnSpacing(12)
            .Children(
                BuildWifiIconBadge(34, net.Connected ? "#8AB4F8" : "#2D3342", net.Connected ? "#111318" : "#E5E7EB"),
                new StackPanel()
                    .Col(1)
                    .VerticalAlignment(VerticalAlignment.Center)
                    .Spacing(2)
                    .Children(
                        new TextBlock()
                            .Text(displaySsid)
                            .FontSize(13)
                            .FontWeight(net.Connected ? FontWeight.SemiBold : FontWeight.Medium)
                            .Foreground("#F3F4F6")
                            .TextTrimming(TextTrimming.CharacterEllipsis),
                        new TextBlock()
                            .Text(subtitle)
                            .FontSize(11)
                            .Foreground("#9CA3AF")));

        if (net.Connected)
        {
            header.Children.Add(
                new Border()
                    .Col(2)
                    .CornerRadius(10)
                    .Background("#2B3F5E")
                    .Padding(10, 4)
                    .VerticalAlignment(VerticalAlignment.Center)
                    .Child(
                        new TextBlock()
                            .Text("Connected")
                            .FontSize(11)
                            .Foreground("#8AB4F8")));
        }

        return header;
    }

    private Button BuildDisconnectRow(string displaySsid) =>
        new Button()
            .Content("Disconnect")
            .FontSize(12)
            .CornerRadius(10)
            .Background("#3B2830")
            .Foreground("#FCA5A5")
            .Padding(14, 6)
            .HorizontalAlignment(HorizontalAlignment.Right)
            .OnClick(async _ => await DisconnectAsync(displaySsid));

    private Grid BuildConnectRow(string ssid, bool isOpen)
    {
        TextBox pwdBox = null!;
        return new Grid()
            .Cols("*,Auto")
            .ColumnSpacing(8)
            .Children(
                new TextBox()
                    .Ref(out pwdBox)
                    .PasswordChar('•')
                    .PlaceholderText(isOpen ? "Open network (no password needed)" : "Password")
                    .Background("#141821")
                    .BorderBrush("#32394A")
                    .CornerRadius(8)
                    .FontSize(12.5)
                    .IsEnabled(!isOpen),
                new Button()
                    .Col(1)
                    .Content("Connect")
                    .FontSize(12)
                    .CornerRadius(8)
                    .Background("#8AB4F8")
                    .Foreground("#111318")
                    .FontWeight(FontWeight.SemiBold)
                    .Padding(16, 6)
                    .OnClick(async _ => await ConnectAsync(ssid, pwdBox.Text ?? string.Empty, isOpen)));
    }

    public async Task RefreshAsync()
    {
        if (_loading)
            return;

        _loading = true;
        _refreshButton.IsEnabled = false;
        _footerStatusText.Text = "Scanning networks...";

        try
        {
            var interfaces = (await SystemServices.listWifiInterfacesAsync()).ToList();
            if (interfaces.Count > 0)
            {
                _interfaces = interfaces;
                _syncingInterface = true;
                try
                {
                    _interfaceComboBox.ItemsSource = _interfaces.Select(i => $"{i.Name} (idx {i.IfIndex})").ToList();
                    var activeIdx = _interfaces.FindIndex(i => i.IfIndex == _selectedIfIndex);
                    if (activeIdx < 0)
                    {
                        activeIdx = 0;
                        _selectedIfIndex = _interfaces[0].IfIndex;
                    }
                    _interfaceComboBox.SelectedIndex = activeIdx;
                    _interfaceComboBox.IsVisible = true;
                }
                finally
                {
                    _syncingInterface = false;
                }

                var iface = _interfaces.FirstOrDefault(i => i.IfIndex == _selectedIfIndex) ?? _interfaces[0];
                SetToggleSilent(iface.Enabled);
                _sourceSubtitleText.Text = "Source: /tmp/wifid.sock";

                if (!iface.Enabled)
                {
                    _radioStatusText.Text = "Wi-Fi is turned off";
                    RenderNetworks([]);
                    _footerStatusText.Text = "Radio disabled";
                    return;
                }

                var rawNets = await SystemServices.scanWifiNetworksAsync(iface.IfIndex);
                var rows = rawNets
                    .Select(n => new NetworkRow(n.Ssid, n.Bssid, n.Frequency, n.Signal, n.SignalLabel, n.Security, n.Connected))
                    .OrderByDescending(n => n.Connected)
                    .ThenByDescending(n => n.Signal)
                    .ToList();

                var active = rows.FirstOrDefault(n => n.Connected);
                _radioStatusText.Text = active != null
                    ? $"Connected to {active.Ssid} ({active.SignalLabel})"
                    : "Not connected";

                RenderNetworks(rows);
                _footerStatusText.Text = rows.Count == 1 ? "1 network found" : $"{rows.Count} networks found";
            }
            else
            {
                _interfaceComboBox.IsVisible = false;
                _sourceSubtitleText.Text = "Source: nmcli (wifid.sock unavailable)";

                var status = await SystemServices.getWifiStatusNmcliAsync();
                SetToggleSilent(status.Enabled);

                if (!status.Enabled)
                {
                    _radioStatusText.Text = "Wi-Fi is turned off";
                    RenderNetworks([]);
                    _footerStatusText.Text = "Radio disabled";
                    return;
                }

                _radioStatusText.Text = status.SignalLabel == "Disconnected"
                    ? "Not connected"
                    : $"{status.Ssid} ({status.SignalLabel})";

                var rows = await ScanWithNmcliAsync();
                RenderNetworks(rows);
                _footerStatusText.Text = rows.Count == 1 ? "1 network found (nmcli)" : $"{rows.Count} networks found (nmcli)";
            }
        }
        catch (Exception ex)
        {
            _footerStatusText.Text = $"Scan failed: {ex.Message}";
        }
        finally
        {
            _refreshButton.IsEnabled = true;
            _loading = false;
        }
    }

    private void SetToggleSilent(bool enabled)
    {
        _syncingToggle = true;
        try
        {
            _wifiToggleSwitch.IsChecked = enabled;
        }
        finally
        {
            _syncingToggle = false;
        }
    }

    private void RenderNetworks(List<NetworkRow> rows)
    {
        _networksPanel.Children.Clear();

        if (rows.Count == 0)
        {
            _networksPanel.Children.Add(
                new Border()
                    .CornerRadius(12)
                    .Background("#1F2430")
                    .Padding(18)
                    .Child(
                        new TextBlock()
                            .Text("No Wi-Fi networks available.")
                            .FontSize(12.5)
                            .Foreground("#9CA3AF")
                            .HorizontalAlignment(HorizontalAlignment.Center)));
            return;
        }

        foreach (var net in rows)
            _networksPanel.Children.Add(BuildNetworkCard(net, rows));
    }

    private async Task ConnectAsync(string ssid, string password, bool isOpen)
    {
        if (string.IsNullOrWhiteSpace(ssid))
        {
            _footerStatusText.Text = "Cannot connect to hidden network without SSID.";
            return;
        }

        _footerStatusText.Text = $"Connecting to {ssid}...";
        var args = isOpen || string.IsNullOrEmpty(password)
            ? $"dev wifi connect \"{ssid}\""
            : $"dev wifi connect \"{ssid}\" password \"{password}\"";

        var ok = await RunNmcliAsync(args);
        _footerStatusText.Text = ok ? $"Connected to {ssid}" : $"Failed to connect to {ssid}";
        if (ok)
        {
            _expandedSsid = null;
            WifiStateChanged?.Invoke();
            await RefreshAsync();
        }
    }

    private async Task DisconnectAsync(string ssid)
    {
        _footerStatusText.Text = $"Disconnecting from {ssid}...";
        var ok = await RunNmcliAsync($"con down \"{ssid}\"");
        _footerStatusText.Text = ok ? $"Disconnected from {ssid}" : $"Failed to disconnect from {ssid}";
        if (ok)
        {
            _expandedSsid = null;
            WifiStateChanged?.Invoke();
            await RefreshAsync();
        }
    }

    private static async Task<List<NetworkRow>> ScanWithNmcliAsync()
    {
        var output = await RunNmcliOutputAsync("-t -f active,ssid,signal,security dev wifi list");
        if (string.IsNullOrWhiteSpace(output))
            return [];

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<NetworkRow>();

        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Split(':');
            if (parts.Length < 4)
                continue;

            var connected = parts[0].Equals("yes", StringComparison.OrdinalIgnoreCase);
            var ssid = parts[1];
            if (string.IsNullOrWhiteSpace(ssid))
                continue;

            if (!seen.Add(ssid) && !connected)
                continue;

            var signal = int.TryParse(parts[2].Trim(), out var pct) ? pct : 0;
            var security = string.IsNullOrWhiteSpace(parts[3]) ? "Open" : parts[3];
            var label = signal >= 70 ? "Strong" : signal >= 40 ? "Good" : "Weak";
            list.Add(new NetworkRow(ssid, string.Empty, 0, signal, label, security, connected));
        }

        return list
            .OrderByDescending(n => n.Connected)
            .ThenByDescending(n => n.Signal)
            .ToList();
    }

    private static async Task<bool> RunNmcliAsync(string arguments)
        => await RunNmcliOutputAsync(arguments) != null;

    private static async Task<string?> RunNmcliOutputAsync(string arguments)
    {
        try
        {
            using var cts = new CancellationTokenSource(8000);
            var psi = new ProcessStartInfo
            {
                FileName = "nmcli",
                Arguments = arguments,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var proc = Process.Start(psi);
            if (proc == null)
                return null;

            var stdoutTask = proc.StandardOutput.ReadToEndAsync(cts.Token);
            await proc.WaitForExitAsync(cts.Token);
            var output = await stdoutTask;
            return proc.ExitCode == 0 ? output : null;
        }
        catch
        {
            return null;
        }
    }

    private async Task OnWifiToggleChangedAsync()
    {
        if (_syncingToggle)
            return;

        var enabled = _wifiToggleSwitch.IsChecked == true;
        _footerStatusText.Text = enabled ? "Turning Wi-Fi on..." : "Turning Wi-Fi off...";
        await SystemServices.setWifiEnabledAsync(enabled);
        WifiStateChanged?.Invoke();
        await RefreshAsync();
    }

    private async Task OnInterfaceSelectionChangedAsync()
    {
        if (_syncingInterface || _interfaceComboBox.SelectedIndex < 0 || _interfaceComboBox.SelectedIndex >= _interfaces.Count)
            return;

        _selectedIfIndex = _interfaces[_interfaceComboBox.SelectedIndex].IfIndex;
        await RefreshAsync();
    }
}
