using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Media;
using AvaloniaHelloWorld.Wayland;

namespace AvaloniaHelloWorld.Shell.Components;

public sealed class RecentsOverlay : UserControl
{
    private readonly WrapPanel _panel;

    public event Action? CloseRequested;
    public event Action<WaylandSurfaceView>? AppSelected;
    public event Action<WaylandSurfaceView>? AppCloseRequested;

    public RecentsOverlay()
    {
        this.MaxWidth(940)
            .MaxHeight(520)
            .MinWidth(400)
            .Content(
                BuildCard(
                    new Grid()
                        .Rows("Auto,*")
                        .Children(
                            BuildHeader(),
                            BuildScrollArea(out _panel))));
    }

    private static Border BuildCard(Control child) =>
        new Border()
            .CornerRadius(18)
            .Background("#CC1C202B")
            .BorderBrush("#44FFFFFF")
            .BorderThickness(1)
            .BoxShadow(BoxShadows.Parse("0 16 40 0 #99000000"))
            .Padding(20)
            .Child(child);

    private Grid BuildHeader() =>
        new Grid()
            .Row(0)
            .Cols("*,Auto")
            .Margin(0, 0, 0, 14)
            .Children(
                new TextBlock()
                    .Text("Open apps")
                    .FontSize(16)
                    .FontWeight(FontWeight.SemiBold)
                    .Foreground("#F3F4F6")
                    .VerticalAlignment(VerticalAlignment.Center),
                new Button()
                    .Col(1)
                    .Content("Close")
                    .Padding(12, 5)
                    .CornerRadius(14)
                    .Background("#2B3140")
                    .Foreground("#E5E7EB")
                    .FontSize(12)
                    .OnClick(_ => CloseRequested?.Invoke()));

    private static ScrollViewer BuildScrollArea(out WrapPanel panel) =>
        new ScrollViewer()
            .Row(1)
            .HorizontalScrollBarVisibility(ScrollBarVisibility.Auto)
            .VerticalScrollBarVisibility(ScrollBarVisibility.Auto)
            .Content(
                new WrapPanel()
                    .Ref(out panel)
                    .HorizontalAlignment(HorizontalAlignment.Center)
                    .VerticalAlignment(VerticalAlignment.Center));

    public void Clear() => _panel.Children.Clear();

    public void Rebuild(
        IReadOnlyList<WaylandSurfaceView> openViews,
        WaylandSurfaceView? activeView,
        IReadOnlyList<Desktop.DesktopAppEntry> allApps,
        Func<XdgToplevelState, Desktop.DesktopAppEntry, bool> matcher,
        Func<XdgToplevelState, string> labelGetter)
    {
        _panel.Children.Clear();

        if (openViews.Count == 0)
        {
            _panel.Children.Add(
                new TextBlock()
                    .Text("No open Wayland apps.")
                    .FontSize(14)
                    .Foreground("#9CA3AF")
                    .Margin(24));
            return;
        }

        foreach (var view in openViews)
            _panel.Children.Add(BuildAppCard(view, ReferenceEquals(view, activeView), allApps, matcher, labelGetter));
    }

    private Border BuildAppCard(
        WaylandSurfaceView view,
        bool isActive,
        IReadOnlyList<Desktop.DesktopAppEntry> allApps,
        Func<XdgToplevelState, Desktop.DesktopAppEntry, bool> matcher,
        Func<XdgToplevelState, string> labelGetter)
    {
        var matchedApp = allApps.FirstOrDefault(a => matcher(view.Toplevel, a));
        var label = labelGetter(view.Toplevel);
        var badge = label.Length >= 2
            ? $"{char.ToUpperInvariant(label[0])}{char.ToLowerInvariant(label[1])}"
            : label.ToUpperInvariant();
        var iconPath = matchedApp?.IconPath?.Value ?? Xdg.getBestIconPath(32, view.Toplevel.AppId)?.Value;

        return new Border()
            .Width(260)
            .Height(185)
            .Margin(8)
            .CornerRadius(14)
            .Background("#151923")
            .BorderBrush(isActive ? "#8AB4F8" : "#2B3242")
            .BorderThickness(isActive ? 2 : 1)
            .ClipToBounds(true)
            .Child(
                new Grid()
                    .Rows("34,*")
                    .Children(
                        BuildAppCardHeader(view, label, badge, iconPath, matchedApp),
                        BuildAppCardPreview(view)));
    }

    private Grid BuildAppCardHeader(
        WaylandSurfaceView view,
        string label,
        string badge,
        string? iconPath,
        Desktop.DesktopAppEntry? matchedApp) =>
        new Grid()
            .Cols("Auto,*,Auto")
            .ColumnSpacing(8)
            .Margin(10, 0, 6, 0)
            .Background("#1E2432")
            .Children(
                ShellIcons.CreateAppIconVisual(iconPath, badge, matchedApp?.AccentHex ?? "#3B82F6", matchedApp?.ForegroundHex ?? "#FFFFFF", 18),
                new TextBlock()
                    .Col(1)
                    .Text(label)
                    .FontSize(12)
                    .Foreground("#F3F4F6")
                    .VerticalAlignment(VerticalAlignment.Center)
                    .TextTrimming(TextTrimming.CharacterEllipsis),
                new Button()
                    .Col(2)
                    .Content("✕")
                    .Width(24)
                    .Height(24)
                    .Padding(0)
                    .CornerRadius(12)
                    .Background(Brushes.Transparent)
                    .Foreground("#D1D5DB")
                    .HorizontalContentAlignment(HorizontalAlignment.Center)
                    .VerticalContentAlignment(VerticalAlignment.Center)
                    .OnClick(_ => AppCloseRequested?.Invoke(view)));

    private Button BuildAppCardPreview(WaylandSurfaceView view)
    {
        Control previewContent = view.LatestBitmap != null
            ? new Image().Source(view.LatestBitmap).Stretch(Stretch.UniformToFill)
            : new TextBlock()
                .Text(view.Toplevel.AppId)
                .Foreground("#6B7280")
                .HorizontalAlignment(HorizontalAlignment.Center)
                .VerticalAlignment(VerticalAlignment.Center);

        return new Button()
            .Row(1)
            .Padding(0)
            .Background("#0E1117")
            .HorizontalAlignment(HorizontalAlignment.Stretch)
            .VerticalAlignment(VerticalAlignment.Stretch)
            .HorizontalContentAlignment(HorizontalAlignment.Stretch)
            .VerticalContentAlignment(VerticalAlignment.Stretch)
            .OnClick(_ => AppSelected?.Invoke(view))
            .Content(previewContent);
    }
}
