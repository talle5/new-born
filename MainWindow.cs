using Avalonia.Controls;
using Avalonia.Markup.Declarative;
using AvaloniaHelloWorld.Shell;
using AvaloniaHelloWorld.Wayland;

namespace AvaloniaHelloWorld;

public sealed class MainWindow : Window
{
    public MainWindow()
    {
        this.Title("Avalonia Wayland Shell")
            .Width(1280)
            .Height(760)
            .WindowStartupLocation(WindowStartupLocation.CenterScreen)
            .Background("#0E1117");
    }

    public MainWindow(WaylandCompositor compositor) : this()
    {
        this.Content(new ShellView(compositor, isDrm: false));
    }
}
