using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Media;
using Avalonia.Threading;

namespace AvaloniaHelloWorld.Shell.Components;

public sealed class LauncherPopup : UserControl
{
    private readonly TextBox _searchTextBox;
    private readonly TextBlock _countText;
    private readonly WrapPanel _appGrid;
    private IReadOnlyList<Desktop.DesktopAppEntry> _allApps = [];

    public event Action<string, string?>? AppLaunchRequested;

    public LauncherPopup()
    {
        this.Width(520)
            .Height(520)
            .Content(
                BuildCard(
                    new Grid()
                        .Rows("54,*")
                        .Children(
                            BuildSearchBar(out _searchTextBox, out _countText),
                            BuildAppGridScroll(out _appGrid))));
    }

    public void SetApps(IReadOnlyList<Desktop.DesktopAppEntry> apps)
    {
        _allApps = apps;
        RebuildGrid(_searchTextBox.Text ?? string.Empty);
    }

    public void Refresh()
    {
        RebuildGrid(_searchTextBox.Text ?? string.Empty);
        Dispatcher.UIThread.Post(() => _searchTextBox.Focus());
    }

    private static Border BuildCard(Control child) =>
        new Border()
            .CornerRadius(18)
            .Background("#CC1C202B")
            .BorderBrush("#44FFFFFF")
            .BorderThickness(1)
            .BoxShadow(BoxShadows.Parse("0 16 40 0 #99000000"))
            .ClipToBounds(true)
            .Child(child);

    private Border BuildSearchBar(out TextBox searchBox, out TextBlock countText) =>
        new Border()
            .Row(0)
            .BorderBrush("#2A303E")
            .BorderThickness(0, 0, 0, 1)
            .Padding(14, 0)
            .Child(
                new Grid()
                    .Cols("Auto,*,Auto")
                    .ColumnSpacing(10)
                    .Children(
                        BuildSearchIcon(),
                        new TextBox()
                            .Col(1)
                            .Ref(out searchBox)
                            .PlaceholderText("Search your device, apps, settings, web...")
                            .Background(Brushes.Transparent)
                            .BorderThickness(0)
                            .FontSize(13.5)
                            .Foreground("#F3F4F6")
                            .VerticalAlignment(VerticalAlignment.Center)
                            .VerticalContentAlignment(VerticalAlignment.Center)
                            .OnTextChanged(_ => RebuildGrid(_searchTextBox.Text ?? string.Empty))
                            .OnKeyDown(OnSearchKeyDown),
                        new TextBlock()
                            .Col(2)
                            .Ref(out countText)
                            .FontSize(11)
                            .Foreground("#6B7280")
                            .VerticalAlignment(VerticalAlignment.Center)));

    private static Border BuildSearchIcon() =>
        new Border()
            .Width(26)
            .Height(26)
            .CornerRadius(13)
            .Background("#252B39")
            .VerticalAlignment(VerticalAlignment.Center)
            .Child(
                new PathIcon()
                    .Data(Geometry.Parse(ShellIcons.SearchIconData))
                    .Width(14)
                    .Height(14)
                    .Foreground("#8AB4F8"));

    private static ScrollViewer BuildAppGridScroll(out WrapPanel appGrid) =>
        new ScrollViewer()
            .Row(1)
            .HorizontalScrollBarVisibility(ScrollBarVisibility.Disabled)
            .VerticalScrollBarVisibility(ScrollBarVisibility.Auto)
            .Padding(14, 12)
            .Content(
                new WrapPanel()
                    .Ref(out appGrid)
                    .Orientation(Orientation.Horizontal)
                    .HorizontalAlignment(HorizontalAlignment.Left));

    private Button BuildAppTile(Desktop.DesktopAppEntry app) =>
        new Button()
            .Width(96)
            .Height(88)
            .Margin(0, 2, 2, 6)
            .CornerRadius(12)
            .Background(Brushes.Transparent)
            .Padding(4)
            .HorizontalContentAlignment(HorizontalAlignment.Center)
            .VerticalContentAlignment(VerticalAlignment.Center)
            .Tip(app.Name)
            .OnClick(_ => AppLaunchRequested?.Invoke(app.ExecFile, app.ExecArgs))
            .Content(
                new StackPanel()
                    .Spacing(8)
                    .HorizontalAlignment(HorizontalAlignment.Center)
                    .VerticalAlignment(VerticalAlignment.Center)
                    .Children(
                        ShellIcons.CreateAppIconVisual(app.IconPath?.Value, app.BadgeText, app.AccentHex, app.ForegroundHex, 46),
                        new TextBlock()
                            .Text(app.Name)
                            .FontSize(11)
                            .Foreground("#E5E7EB")
                            .TextAlignment(TextAlignment.Center)
                            .TextTrimming(TextTrimming.CharacterEllipsis)
                            .MaxWidth(86)
                            .HorizontalAlignment(HorizontalAlignment.Center)));

    private void OnSearchKeyDown(KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;

        var query = _searchTextBox.Text?.Trim() ?? string.Empty;
        if (query.Length == 0)
            return;

        var match = _allApps.FirstOrDefault(a =>
            a.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            a.Id.Contains(query, StringComparison.OrdinalIgnoreCase));

        if (match != null)
        {
            AppLaunchRequested?.Invoke(match.ExecFile, match.ExecArgs);
        }
        else
        {
            var parts = query.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
            AppLaunchRequested?.Invoke(parts[0], parts.Length > 1 ? parts[1] : null);
        }

        _searchTextBox.Text = string.Empty;
        e.Handled = true;
    }

    private void RebuildGrid(string query)
    {
        _appGrid.Children.Clear();

        bool hasFilter = !string.IsNullOrWhiteSpace(query);
        int count = 0;

        foreach (var app in _allApps)
        {
            if (hasFilter &&
                !app.Name.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !app.Id.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            _appGrid.Children.Add(BuildAppTile(app));
            count++;
        }

        _countText.Text = $"{count} apps";
    }
}
