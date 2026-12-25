namespace Ungenuity.App.Avalonia.Services;

public sealed record AvaloniaCommandLineOptions(
    bool ShowDesignGallery,
    bool EnableHidTrace,
    bool StartMinimized = false,
    byte? CommandByte = null)
{
    public const string GalleryArgument = "--gallery";
    public const string HidTraceArgument = "--hid-trace";
    public const string MinimizedArgument = "--minimized";

    public bool IsControlCommand => CommandByte.HasValue;

    public static AvaloniaCommandLineOptions Parse(string[]? args)
    {
        if (args is null || args.Length == 0)
        {
            return new AvaloniaCommandLineOptions(ShowDesignGallery: false, EnableHidTrace: false, StartMinimized: false);
        }

        bool showGallery = HasFlag(args, GalleryArgument);
        bool hidTrace = HasFlag(args, HidTraceArgument);
        bool startMinimized = HasFlag(args, MinimizedArgument);
        byte? commandByte = ParseControlCommand(args);
        return new AvaloniaCommandLineOptions(showGallery, hidTrace, startMinimized, commandByte);
    }

    private static byte? ParseControlCommand(string[] args)
    {
        if (HasFlag(args, "toggle-mic-mute", "mic-mute"))
        {
            return SingleInstanceCommands.ToggleMicMute;
        }

        if (HasFlag(args, "toggle-sidetone", "sidetone"))
        {
            return SingleInstanceCommands.ToggleSidetone;
        }

        if (HasFlag(args, "toggle-eq-bypass", "eq-bypass"))
        {
            return SingleInstanceCommands.ToggleEqBypass;
        }

        if (HasFlag(args, "toggle-rnnoise", "rnnoise"))
        {
            return SingleInstanceCommands.ToggleRnNoise;
        }

        if (HasFlag(args, "quit", "exit"))
        {
            return SingleInstanceCommands.Quit;
        }

        return null;
    }

    private static bool HasFlag(string[] args, params string[] names) =>
        args.Any(arg =>
        {
            string normalized = arg.Trim().TrimStart('-');
            return names.Any(name => string.Equals(normalized, name.TrimStart('-'), StringComparison.OrdinalIgnoreCase));
        });
}
