using Ungenuity.Audio.Linux;
using Ungenuity.Core.Models;

namespace Ungenuity.Linux.Tests;

public sealed class LinuxSpatialAudioServiceTests
{
    [Fact]
    public async Task HeSuViIsAvailableAndAccepted()
    {
        var service = new LinuxSpatialAudioService();

        IReadOnlyList<SpatialMode> modes = await service.GetAvailableModesAsync();
        SpatialSwitchResult result = await service.SetModeAsync(SpatialMode.HeSuVi);

        Assert.Equal([SpatialMode.Off, SpatialMode.HeSuVi], modes);
        Assert.True(result.Succeeded);
        Assert.Equal(SpatialMode.HeSuVi, await service.GetActiveModeAsync());
    }

    [Theory]
    [InlineData(SpatialMode.DtsHeadphoneX)]
    [InlineData(SpatialMode.WindowsSonic)]
    public async Task WindowsOnlyModesAreRejectedAndDoNotChangeActiveMode(SpatialMode mode)
    {
        var service = new LinuxSpatialAudioService();
        await service.SetModeAsync(SpatialMode.Off);

        SpatialSwitchResult result = await service.SetModeAsync(mode);

        Assert.False(result.Succeeded);
        Assert.Contains("Windows-only", result.ErrorMessage);
        Assert.Equal(SpatialMode.Off, await service.GetActiveModeAsync());
    }
}
