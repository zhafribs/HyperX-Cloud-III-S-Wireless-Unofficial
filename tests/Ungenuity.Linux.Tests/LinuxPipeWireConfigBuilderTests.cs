using Ungenuity.Audio.Linux;
using Ungenuity.Core.Models;

namespace Ungenuity.Linux.Tests;

public sealed class LinuxPipeWireConfigBuilderTests
{
    private const string RnNoisePlugin = "/nix/store/fake/librnnoise_ladspa.so";

    [Fact]
    public void BuildPlaybackConfig_ReturnsNullForFlatEq()
    {
        string? config = LinuxPipeWireConfigBuilder.BuildPlaybackConfig(
            EqProfile.CreateFlat(),
            "alsa_output.usb-HyperX_Cloud_III_S_Wireless.analog-stereo");

        Assert.Null(config);
    }

    [Fact]
    public void BuildPlaybackConfig_ReturnsNullWithoutTargetSink()
    {
        EqProfile eq = EqProfile.CreateFlat() with
        {
            Bands = [new EqBand(1000, 3.0), .. EqProfile.CreateFlat().Bands.Skip(1)],
        };
        Assert.Null(LinuxPipeWireConfigBuilder.BuildPlaybackConfig(eq, null));
    }

    [Fact]
    public void BuildPlaybackConfig_AppliesAutoHeadroomPreampAndLinksBands()
    {
        var bands = EqProfile.DefaultBandFrequenciesHz
            .Select((freq, i) => new EqBand(freq, i == 0 ? 6.0 : 0.0))
            .ToArray();
        var eq = new EqProfile("Test", PreampDb: 1.0, Bands: bands);

        string? config = LinuxPipeWireConfigBuilder.BuildPlaybackConfig(
            eq,
            "alsa_output.usb-HP__Inc_HyperX_Cloud_III_S_Wireless.analog-stereo");

        Assert.NotNull(config);
        // Effective preamp = 1.0 dB - 6.0 dB = -5.0 dB -> 10^(-5/20) = 0.562341
        Assert.Contains("label = linear", config);
        Assert.Contains("\"Mult\" = 0.562341", config);
        Assert.Contains("label = bq_peaking", config);
        Assert.Contains("\"Freq\" = 32", config);
        Assert.Contains("\"Gain\" = 6", config);
        Assert.Contains("output = \"preamp:Out\" input = \"band0:In\"", config);
        Assert.Contains("node.name = \"effect_input.hyprx_playback\"", config);
        Assert.Contains("media.class = \"Audio/Sink\"", config);
        Assert.Contains("target.object = \"alsa_output.usb-HP__Inc_HyperX_Cloud_III_S_Wireless.analog-stereo\"", config);
    }

    [Fact]
    public void BuildPlaybackConfig_OnlyIncludesNonZeroBands()
    {
        var bands = EqProfile.DefaultBandFrequenciesHz
            .Select((freq, i) => new EqBand(freq, i == 5 ? -2.5 : 0.0))
            .ToArray();
        var eq = new EqProfile("Test", PreampDb: 0.0, Bands: bands);

        string? config = LinuxPipeWireConfigBuilder.BuildPlaybackConfig(eq, "sink");

        Assert.NotNull(config);
        Assert.Contains("name = band5", config);
        Assert.DoesNotContain("name = band0", config);
        Assert.Contains("\"Freq\" = 1000", config);
        Assert.Contains("\"Gain\" = -2.5", config);
        Assert.DoesNotContain("links = [", config);
    }

    [Fact]
    public void BuildMicConfig_ReturnsNullForDefaultSettings()
    {
        Assert.Null(LinuxPipeWireConfigBuilder.BuildMicConfig(
            MicDspSettings.Default,
            "alsa_input.usb-HyperX_Cloud_III_S_Wireless.mono-fallback",
            RnNoisePlugin));
    }

    [Fact]
    public void BuildMicConfig_BuildsChainedRnNoiseHighPassEqAndGain()
    {
        var settings = new MicDspSettings(
            RnNoiseEnabled: true,
            RnnoiseChunkData: null,
            HighPassEnabled: true,
            HighPassHz: 90.0,
            LowGainDb: -2.0,
            MidGainDb: 3.0,
            HighGainDb: 1.5,
            GainDb: 2.0);

        // Use an existing file because the builder verifies plugin availability.
        string plugin = Path.Combine(Path.GetTempPath(), $"hyprx-rnnoise-{Guid.NewGuid():N}.so");
        File.WriteAllBytes(plugin, []);
        try
        {
            string? config = LinuxPipeWireConfigBuilder.BuildMicConfig(settings, "alsa_input.mic", plugin);

            Assert.NotNull(config);
            Assert.Contains($"plugin = \"{plugin}\"", config);
            Assert.Contains("label = noise_suppressor_mono", config);
            Assert.Contains("label = bq_highpass", config);
            Assert.Contains("label = bq_lowshelf", config);
            Assert.Contains("label = bq_peaking", config);
            Assert.Contains("label = bq_highshelf", config);
            Assert.Contains("label = linear", config);
            Assert.Contains("output = \"rnnoise:Output\" input = \"highpass:In\"", config);
            Assert.Contains("output = \"highShelf:Out\" input = \"gain:In\"", config);
            Assert.Contains("node.name = \"hyprx_mic\"", config);
            Assert.Contains("media.class = \"Audio/Source\"", config);
            Assert.Contains("target.object = \"alsa_input.mic\"", config);
            Assert.Contains("audio.rate = 48000", config);
        }
        finally
        {
            File.Delete(plugin);
        }
    }

    [Fact]
    public void BuildMicConfig_ThrowsWhenRnNoiseRequestedWithoutPlugin()
    {
        var settings = new MicDspSettings(RnNoiseEnabled: true);

        Assert.Throws<InvalidOperationException>(() =>
            LinuxPipeWireConfigBuilder.BuildMicConfig(settings, "alsa_input.mic", null));
    }

    [Fact]
    public void BuildMicConfig_ThrowsWhenRnNoisePluginFileIsMissing()
    {
        var settings = new MicDspSettings(RnNoiseEnabled: true);

        Assert.Throws<InvalidOperationException>(() =>
            LinuxPipeWireConfigBuilder.BuildMicConfig(settings, "alsa_input.mic", "/does/not/exist/librnnoise_ladspa.so"));
    }
}
