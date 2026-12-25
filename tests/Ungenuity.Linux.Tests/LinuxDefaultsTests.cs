using Ungenuity.App.Avalonia.Services.Fallback;
using Ungenuity.Audio.Linux;
using Ungenuity.Core.Models;

namespace Ungenuity.Linux.Tests;

public sealed class LinuxDefaultsTests
{
    [Fact]
    public void DefaultProfiles_MatchSavedLinuxPreferences()
    {
        IReadOnlyList<UserProfile> profiles = UserProfile.CreateDefaultProfiles();
        UserProfile flat = profiles.Single(p => p.Id == "flat");
        UserProfile competitive = profiles.Single(p => p.Id == "competitive-fps");

        foreach (UserProfile profile in new[] { flat, competitive })
        {
            Assert.Equal(SpatialMode.HeSuVi, profile.SpatialMode);
            Assert.Equal("~/.local/share/hyperx-cloud3s/hrir/dtshx.wav", profile.HeSuViWavPath);
            Assert.Equal(0, profile.AutoPowerOffMinutes);
            Assert.True(profile.VoicePromptsEnabled);
            Assert.True(profile.HardwareEqEnabled);
        }

        Assert.False(competitive.SidetoneEnabled);
        Assert.Equal(50, competitive.SidetoneLevelPercent);
        Assert.Equal(0.0, competitive.MicDspSettings.LowGainDb);
        Assert.Equal(0.0, competitive.MicDspSettings.MidGainDb);
        Assert.Equal(0.0, competitive.MicDspSettings.HighGainDb);
        Assert.True(competitive.MicDspSettings.RnNoiseEnabled);
        Assert.True(competitive.MicDspSettings.HighPassEnabled);
    }

    [Fact]
    public async Task FallbackProfileStore_SeedsCompetitiveFpsAsActiveOnLinux()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), $"hyprx-profile-seed-{Guid.NewGuid():N}.json");
        try
        {
            var store = new FallbackJsonProfileStore(tempPath);
            string? activeId = await store.GetActiveProfileIdAsync();
            IReadOnlyList<UserProfile> profiles = await store.LoadAllAsync();

            Assert.Equal("competitive-fps", activeId);
            Assert.Equal(4, profiles.Count);
            Assert.Equal("~/.local/share/hyperx-cloud3s/hrir/dtshx.wav",
                profiles.Single(p => p.Id == "competitive-fps").HeSuViWavPath);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
    }

    [Fact]
    public void ResolveHeSuViWavPath_ExpandsTildeToUserHome()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        string resolved = LinuxPipeWireConfigBuilder.ResolveHeSuViWavPath("~/.local/share/hyperx-cloud3s/hrir/dtshx.wav");

        Assert.Equal(Path.Combine(home, ".local/share/hyperx-cloud3s/hrir/dtshx.wav"), resolved);
    }

    [Fact]
    public void ResolveHeSuViWavPath_FallsBackToBundledHrirFromEnvDirectory()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"hyprx-hrir-{Guid.NewGuid():N}");
        string fileName = $"test-hrir-{Guid.NewGuid():N}.wav";
        Directory.CreateDirectory(tempDir);
        File.WriteAllBytes(Path.Combine(tempDir, fileName), []);
        string? previous = Environment.GetEnvironmentVariable("HYPRX_HRIR_DIR");
        try
        {
            Environment.SetEnvironmentVariable("HYPRX_HRIR_DIR", tempDir);
            string resolved = LinuxPipeWireConfigBuilder.ResolveHeSuViWavPath(
                $"~/.local/share/hyperx-cloud3s/hrir/{fileName}");

            Assert.Equal(Path.GetFullPath(Path.Combine(tempDir, fileName)), resolved);
        }
        finally
        {
            Environment.SetEnvironmentVariable("HYPRX_HRIR_DIR", previous);
            Directory.Delete(tempDir, recursive: true);
        }
    }
}
