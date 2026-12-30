using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Media;

namespace AvaloniaHelloWorld.Shell;

/// <summary>
/// ChromeOS-style dark on-screen virtual keyboard (100% C# declarative markup).
/// All buttons are Focusable=False so tapping keys never steals focus from the active Wayland surface.
/// </summary>
public sealed class VirtualKeyboardView : UserControl
{
    private const uint KeyBackspace = 14;
    private const uint KeyEnter = 28;
    private const uint KeyLeft = 105;
    private const uint KeyRight = 106;

    private static readonly SolidColorBrush KeyBg = new(Color.Parse("#252B39"));
    private static readonly SolidColorBrush ActionKeyBg = new(Color.Parse("#2F3647"));
    private static readonly SolidColorBrush ActiveActionBg = new(Color.Parse("#8AB4F8"));
    private static readonly SolidColorBrush KeyFg = new(Color.Parse("#F3F4F6"));
    private static readonly SolidColorBrush DarkFg = new(Color.Parse("#111318"));

    private readonly StackPanel _rowsHost;
    private bool _shift;
    private bool _symbols;

    public event Action<string>? TextSubmitted;
    public event Action<uint>? SpecialKeyPressed;
    public event Action? HideRequested;

    public VirtualKeyboardView()
    {
        this.Height(226)
            .Background("#F5171B24")
            .Content(
                new Border()
                    .BorderBrush("#262C38")
                    .BorderThickness(0, 1, 0, 0)
                    .Padding(10)
                    .Child(
                        new StackPanel()
                            .Ref(out _rowsHost)
                            .Spacing(7)
                            .HorizontalAlignment(HorizontalAlignment.Stretch)
                            .VerticalAlignment(VerticalAlignment.Center)));

        BuildRows();
    }

    private void BuildRows()
    {
        _rowsHost.Children.Clear();

        string[] row1Keys = _symbols
            ? ["1", "2", "3", "4", "5", "6", "7", "8", "9", "0"]
            : ["q", "w", "e", "r", "t", "y", "u", "i", "o", "p"];

        string[] row2Keys = _symbols
            ? ["@", "#", "$", "%", "&", "-", "+", "(", ")"]
            : ["a", "s", "d", "f", "g", "h", "j", "k", "l"];

        string[] row3Keys = _symbols
            ? ["!", "\"", "'", ":", ";", "_", "=", "?"]
            : ["z", "x", "c", "v", "b", "n", "m", ",", "."];

        var row1 = CreateRowGrid();
        foreach (var ch in row1Keys)
            AddTextKey(row1, ApplyShift(ch), 1);
        AddSpecialKey(row1, "⌫", KeyBackspace, 1.4, ActionKeyBg, KeyFg);
        _rowsHost.Children.Add(row1);

        var row2 = CreateRowGrid();
        foreach (var ch in row2Keys)
            AddTextKey(row2, ApplyShift(ch), 1);
        AddSpecialKey(row2, "↵", KeyEnter, 1.7, ActiveActionBg, DarkFg);
        _rowsHost.Children.Add(row2);

        var row3 = CreateRowGrid();
        AddActionKey(row3, "⇧", 1.35, _shift ? ActiveActionBg : ActionKeyBg, _shift ? DarkFg : KeyFg, () =>
        {
            _shift = !_shift;
            BuildRows();
        });
        foreach (var ch in row3Keys)
            AddTextKey(row3, ApplyShift(ch), 1);
        _rowsHost.Children.Add(row3);

        var row4 = CreateRowGrid();
        AddActionKey(row4, _symbols ? "ABC" : "?123", 1.5, _symbols ? ActiveActionBg : ActionKeyBg, _symbols ? DarkFg : KeyFg, () =>
        {
            _symbols = !_symbols;
            BuildRows();
        });
        AddTextKey(row4, "/", 0.9);
        AddActionKey(row4, "Space", 4.6, KeyBg, KeyFg, () => TextSubmitted?.Invoke(" "));
        AddSpecialKey(row4, "←", KeyLeft, 0.95, ActionKeyBg, KeyFg);
        AddSpecialKey(row4, "→", KeyRight, 0.95, ActionKeyBg, KeyFg);
        AddActionKey(row4, "⌄", 1.1, ActionKeyBg, KeyFg, () => HideRequested?.Invoke());
        _rowsHost.Children.Add(row4);
    }

    private string ApplyShift(string value)
        => !_symbols && _shift ? value.ToUpperInvariant() : value;

    private static Grid CreateRowGrid() =>
        new Grid()
            .ColumnSpacing(6)
            .Height(45);

    private static void AppendColumn(Grid row, double starWidth, Control control)
    {
        var idx = row.ColumnDefinitions.Count;
        row.ColumnDefinitions.Add(new ColumnDefinition(starWidth, GridUnitType.Star));
        Grid.SetColumn(control, idx);
        row.Children.Add(control);
    }

    private void AddTextKey(Grid row, string label, double starWidth)
    {
        var btn = CreateKeyButton(label, KeyBg, KeyFg)
            .OnClick(_ =>
            {
                TextSubmitted?.Invoke(label);
                if (_shift && !_symbols)
                {
                    _shift = false;
                    BuildRows();
                }
            });
        AppendColumn(row, starWidth, btn);
    }

    private void AddSpecialKey(Grid row, string label, uint evdevKey, double starWidth, IBrush bg, IBrush fg)
    {
        var btn = CreateKeyButton(label, bg, fg)
            .OnClick(_ => SpecialKeyPressed?.Invoke(evdevKey));
        AppendColumn(row, starWidth, btn);
    }

    private static void AddActionKey(Grid row, string label, double starWidth, IBrush bg, IBrush fg, Action onClick)
    {
        var btn = CreateKeyButton(label, bg, fg)
            .OnClick(_ => onClick());
        AppendColumn(row, starWidth, btn);
    }

    private static Button CreateKeyButton(string label, IBrush bg, IBrush fg) =>
        new Button()
            .Content(label)
            .FontSize(label.Length > 2 ? 12 : 16)
            .FontWeight(FontWeight.Medium)
            .Background(bg)
            .Foreground(fg)
            .CornerRadius(10)
            .HorizontalAlignment(HorizontalAlignment.Stretch)
            .VerticalAlignment(VerticalAlignment.Stretch)
            .HorizontalContentAlignment(HorizontalAlignment.Center)
            .VerticalContentAlignment(VerticalAlignment.Center)
            .Padding(0)
            .Focusable(false);
}
