using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using AvaloniaHelloWorld.Shell;
using AvaloniaHelloWorld.Wayland;

namespace AvaloniaHelloWorld;

public sealed class App : Application
{
    public WaylandCompositor? Compositor { get; private set; }

    public override void Initialize()
    {
        RequestedThemeVariant = ThemeVariant.Dark;

        Styles.Add(new FluentTheme());

        Styles.Add(new Style(x => x.OfType<Slider>().Class("chromeos-slider"))
        {
            Setters =
            {
                new Setter(Layoutable.MinHeightProperty, 24.0),
                new Setter(Layoutable.VerticalAlignmentProperty, VerticalAlignment.Center),
                new Setter(TemplatedControl.ForegroundProperty, Brush.Parse("#8AB4F8"))
            }
        });

        Styles.Add(new Style(x => x.OfType<Slider>().Class("chromeos-slider").Template().OfType<Thumb>())
        {
            Setters =
            {
                new Setter(Layoutable.WidthProperty, 12.0),
                new Setter(Layoutable.HeightProperty, 12.0),
                new Setter(TemplatedControl.BackgroundProperty, Brush.Parse("#8AB4F8")),
                new Setter(TemplatedControl.BorderThicknessProperty, new Thickness(0))
            }
        });

        Styles.Add(new Style(x => x.OfType<Slider>().Class("chromeos-slider").Template().OfType<RepeatButton>().Name("PART_DecreaseButton"))
        {
            Setters =
            {
                new Setter(TemplatedControl.BackgroundProperty, Brush.Parse("#8AB4F8")),
                new Setter(Layoutable.HeightProperty, 3.0)
            }
        });

        Styles.Add(new Style(x => x.OfType<Slider>().Class("chromeos-slider").Template().OfType<RepeatButton>().Name("PART_IncreaseButton"))
        {
            Setters =
            {
                new Setter(TemplatedControl.BackgroundProperty, Brush.Parse("#3D4556")),
                new Setter(Layoutable.HeightProperty, 3.0)
            }
        });
    }

    public override void OnFrameworkInitializationCompleted()
    {
        var isDrm = ApplicationLifetime is ISingleViewApplicationLifetime;
        var compositor = new WaylandCompositor(enableDmabuf: isDrm);
        compositor.Start();
        Compositor = compositor;

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = new MainWindow(compositor);
            desktop.ShutdownRequested += (_, _) => compositor.Dispose();
        }
        else if (ApplicationLifetime is ISingleViewApplicationLifetime singleView)
        {
            singleView.MainView = new ShellView(compositor, isDrm: true);
        }

        base.OnFrameworkInitializationCompleted();
    }
}
