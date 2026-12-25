using Ungenuity.App.Avalonia.Services;
using Ungenuity.Presentation.Services;

namespace Ungenuity.Linux.Tests;

public sealed class SingleInstanceCommandsTests
{
    [Theory]
    [InlineData("--toggle-mic-mute", SingleInstanceCommands.ToggleMicMute)]
    [InlineData("toggle-sidetone", SingleInstanceCommands.ToggleSidetone)]
    [InlineData("--toggle-eq-bypass", SingleInstanceCommands.ToggleEqBypass)]
    [InlineData("--rnnoise", SingleInstanceCommands.ToggleRnNoise)]
    [InlineData("--quit", SingleInstanceCommands.Quit)]
    public void Parse_ReadsLinuxControlCommandFlags(string argument, byte expectedCommand)
    {
        AvaloniaCommandLineOptions options = AvaloniaCommandLineOptions.Parse([argument]);

        Assert.True(options.IsControlCommand);
        Assert.Equal(expectedCommand, options.CommandByte);
    }

    [Fact]
    public void Parse_NoCommandForNormalLaunch()
    {
        AvaloniaCommandLineOptions options = AvaloniaCommandLineOptions.Parse(["--minimized"]);

        Assert.False(options.IsControlCommand);
        Assert.True(options.StartMinimized);
    }

    [Fact]
    public void UnixIpc_ForwardsCommandsAndStillActivatesWindow()
    {
        string tempDirectory = Path.Combine(Path.GetTempPath(), $"hyprx-ipc-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDirectory);
        string? previousRuntimeDir = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        string channel = $"HyprXTest.{Guid.NewGuid():N}";

        try
        {
            Environment.SetEnvironmentVariable("XDG_RUNTIME_DIR", tempDirectory);

            using SingleInstanceCoordinator primary = SingleInstanceCoordinator.Acquire(channel);
            Assert.True(primary.IsPrimaryInstance);

            byte? receivedCommand = null;
            int activations = 0;
            primary.StartListening(
                new InlineDispatcher(),
                () => activations++,
                command => receivedCommand = command);

            using SingleInstanceCoordinator secondary = SingleInstanceCoordinator.Acquire(channel);
            Assert.False(secondary.IsPrimaryInstance);

            Assert.True(secondary.TrySendCommand(SingleInstanceCommands.ToggleMicMute, TimeSpan.FromSeconds(2)));
            Assert.Equal(SingleInstanceCommands.ToggleMicMute, receivedCommand);
            Assert.Equal(0, activations);

            Assert.True(secondary.TrySignalPrimary(TimeSpan.FromSeconds(2)));
            Assert.Equal(1, activations);
            Assert.Equal(SingleInstanceCommands.ToggleMicMute, receivedCommand);
        }
        finally
        {
            Environment.SetEnvironmentVariable("XDG_RUNTIME_DIR", previousRuntimeDir);
            try
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
            catch (IOException)
            {
                // Best-effort temp cleanup.
            }
        }
    }

    private sealed class InlineDispatcher : IUiDispatcher
    {
        public void Invoke(Action action) => action();

        public Task InvokeAsync(Action action)
        {
            action();
            return Task.CompletedTask;
        }
    }
}
