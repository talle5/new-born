using System;
using Avalonia;
using Avalonia.LinuxFramebuffer;

namespace AvaloniaHelloWorld;

sealed class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        var builder = BuildAvaloniaApp();

        if (Array.IndexOf(args, "--drm") >= 0)
        {
            string? card = null;
            var cardIndex = Array.IndexOf(args, "--card");
            if (cardIndex >= 0 && cardIndex + 1 < args.Length)
                card = args[cardIndex + 1];

            return builder.StartLinuxDrm(
                args: args,
                card: card,
                connectorsForceProbe: false,
                options: new DrmOutputOptions
                {
                    Scaling = 1.0
                });
        }

        return builder.StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
