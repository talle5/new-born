using Avalonia.Controls;
using Avalonia.Media;

namespace AvaloniaHelloWorld;

/// <summary>
/// Ergonomic hex-string brush and ToolTip helpers for Avalonia.Markup.Declarative.
/// </summary>
public static class DeclarativeExtensions
{
    public static Border Background(this Border control, string hex)
    {
        control.Background = Brush.Parse(hex);
        return control;
    }

    public static Border BorderBrush(this Border control, string hex)
    {
        control.BorderBrush = Brush.Parse(hex);
        return control;
    }

    public static Grid Background(this Grid control, string hex)
    {
        control.Background = Brush.Parse(hex);
        return control;
    }

    public static StackPanel Background(this StackPanel control, string hex)
    {
        control.Background = Brush.Parse(hex);
        return control;
    }

    public static Window Background(this Window control, string hex)
    {
        control.Background = Brush.Parse(hex);
        return control;
    }

    public static UserControl Background(this UserControl control, string hex)
    {
        control.Background = Brush.Parse(hex);
        return control;
    }

    public static Button Background(this Button control, string hex)
    {
        control.Background = Brush.Parse(hex);
        return control;
    }

    public static Button Foreground(this Button control, string hex)
    {
        control.Foreground = Brush.Parse(hex);
        return control;
    }

    public static TextBox Background(this TextBox control, string hex)
    {
        control.Background = Brush.Parse(hex);
        return control;
    }

    public static TextBox Foreground(this TextBox control, string hex)
    {
        control.Foreground = Brush.Parse(hex);
        return control;
    }

    public static TextBox BorderBrush(this TextBox control, string hex)
    {
        control.BorderBrush = Brush.Parse(hex);
        return control;
    }

    public static TextBlock Foreground(this TextBlock control, string hex)
    {
        control.Foreground = Brush.Parse(hex);
        return control;
    }

    public static PathIcon Foreground(this PathIcon control, string hex)
    {
        control.Foreground = Brush.Parse(hex);
        return control;
    }

    public static T Tip<T>(this T control, string text) where T : Control
    {
        ToolTip.SetTip(control, text);
        return control;
    }
}
