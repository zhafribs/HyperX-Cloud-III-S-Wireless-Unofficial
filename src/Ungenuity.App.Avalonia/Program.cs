using Avalonia;
using Ungenuity.App.Avalonia.Services;

namespace Ungenuity.App.Avalonia;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        AvaloniaCommandLineOptions options = AvaloniaCommandLineOptions.Parse(args);

        if (options.CommandByte.HasValue)
        {
            using SingleInstanceCoordinator commandCoordinator = SingleInstanceCoordinator.Acquire();
            if (commandCoordinator.IsPrimaryInstance)
            {
                Console.Error.WriteLine("Cloud III S Control is not running. Launch the app first.");
                return 1;
            }

            bool sent = commandCoordinator.TrySendCommand(options.CommandByte.Value, TimeSpan.FromSeconds(2));
            if (!sent)
            {
                Console.Error.WriteLine("Cloud III S Control did not acknowledge the command.");
                return 1;
            }

            return 0;
        }

        SingleInstanceCoordinator? singleInstance = null;
        if (!options.ShowDesignGallery)
        {
            singleInstance = SingleInstanceCoordinator.Acquire();
            if (!singleInstance.IsPrimaryInstance)
            {
                singleInstance.TrySignalPrimary();
                singleInstance.Dispose();
                return 0;
            }

            App.SetSingleInstanceCoordinator(singleInstance);
        }

        try
        {
            return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            App.ReleaseSingleInstanceCoordinator();
        }
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .With(new Win32PlatformOptions
            {
                RenderingMode = [Win32RenderingMode.AngleEgl, Win32RenderingMode.Wgl, Win32RenderingMode.Software],
            })
            .With(new X11PlatformOptions
            {
                RenderingMode = [X11RenderingMode.Glx, X11RenderingMode.Egl, X11RenderingMode.Software],
                UseDBusMenu = true,
                WmClass = "ungenuity",
            })
            .LogToTrace();
}
