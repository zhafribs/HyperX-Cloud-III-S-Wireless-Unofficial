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
    public void BuildPlaybackConfig_HeSuViWithFlatEqStillBuildsConvolverConfig()
    {
        string wavPath = Path.Combine(Path.GetTempPath(), $"hyprx-hesuvi-{Guid.NewGuid():N}.wav");
        File.WriteAllBytes(wavPath, []);
        try
        {
            string? config = LinuxPipeWireConfigBuilder.BuildPlaybackConfig(
                EqProfile.CreateFlat(),
                "alsa_output.headset",
                SpatialMode.HeSuVi,
                wavPath);

            Assert.NotNull(config);
            Assert.Contains("label = convolver", config);
            Assert.Contains("channel = 0", config);
            Assert.Contains("channel = 13", config);
            Assert.Contains("name = convFL_L", config);
            Assert.Contains("name = convLFE_R", config);
            Assert.Contains("audio.channels = 8", config);
            Assert.Contains("audio.position = [ FL FR FC LFE RL RR SL SR ]", config);
            Assert.Contains("inputs = [ \"copyFL:In\" \"copyFR:In\" \"copyFC:In\" \"copyLFE:In\" \"copyRL:In\" \"copyRR:In\" \"copySL:In\" \"copySR:In\" ]", config);
            Assert.Contains("outputs = [ \"mixL:Out\" \"mixR:Out\" ]", config);
            Assert.Contains("target.object = \"alsa_output.headset\"", config);
            Assert.DoesNotContain("postPre", config);

            // inputs/outputs must be inside filter.graph, before capture.props.
            int inputsIndex = config.IndexOf("inputs =", StringComparison.Ordinal);
            int outputsIndex = config.IndexOf("outputs =", StringComparison.Ordinal);
            int captureIndex = config.IndexOf("capture.props =", StringComparison.Ordinal);
            Assert.True(inputsIndex > config.IndexOf("filter.graph", StringComparison.Ordinal));
            Assert.True(outputsIndex > inputsIndex);
            Assert.True(captureIndex > outputsIndex);
        }
        finally
        {
            File.Delete(wavPath);
        }
    }

    [Fact]
    public void BuildPlaybackConfig_HeSuViWithEqAddsPostSpatialStereoEq()
    {
        string wavPath = Path.Combine(Path.GetTempPath(), $"hyprx-hesuvi-{Guid.NewGuid():N}.wav");
        File.WriteAllBytes(wavPath, []);
        try
        {
            var bands = EqProfile.DefaultBandFrequenciesHz
                .Select((freq, i) => new EqBand(freq, i == 0 ? 3.0 : 0.0))
                .ToArray();
            var eq = new EqProfile("Test", PreampDb: 0.5, Bands: bands);

            string? config = LinuxPipeWireConfigBuilder.BuildPlaybackConfig(eq, "sink", SpatialMode.HeSuVi, wavPath);

            Assert.NotNull(config);
            Assert.Contains("name = postPreL", config);
            Assert.Contains("name = postPreR", config);
            Assert.Contains("name = postBand0L", config);
            Assert.Contains("name = postBand0R", config);
            Assert.Contains("output = \"mixL:Out\" input = \"postPreL:In\"", config);
            Assert.Contains("output = \"mixR:Out\" input = \"postPreR:In\"", config);
            Assert.Contains("outputs = [ \"postBand0L:Out\" \"postBand0R:Out\" ]", config);
        }
        finally
        {
            File.Delete(wavPath);
        }
    }

    [Fact]
    public void BuildPlaybackConfig_HeSuViMissingFileFallsBackToFlatNull()
    {
        string? config = LinuxPipeWireConfigBuilder.BuildPlaybackConfig(
            EqProfile.CreateFlat(),
            "sink",
            SpatialMode.HeSuVi,
            "/does/not/exist/hrir.wav");
        Assert.Null(config);
    }

    [Fact]
    public void BuildPlaybackConfig_HeSuViMissingFileFallsBackToNormalEq()
    {
        var bands = EqProfile.DefaultBandFrequenciesHz
            .Select((freq, i) => new EqBand(freq, i == 0 ? 3.0 : 0.0))
            .ToArray();
        var eq = new EqProfile("Test", PreampDb: 0.0, Bands: bands);

        string? config = LinuxPipeWireConfigBuilder.BuildPlaybackConfig(
            eq,
            "sink",
            SpatialMode.HeSuVi,
            "/does/not/exist/hrir.wav");

        Assert.NotNull(config);
        Assert.DoesNotContain("label = convolver", config);
        Assert.Contains("label = bq_peaking", config);
    }

    [Fact]
    public void BuildPlaybackConfig_HeSuViWithoutPathFallsBackToNormalEq()
    {
        var bands = EqProfile.DefaultBandFrequenciesHz
            .Select((freq, i) => new EqBand(freq, i == 0 ? 3.0 : 0.0))
            .ToArray();
        var eq = new EqProfile("Test", PreampDb: 0.0, Bands: bands);

        string? config = LinuxPipeWireConfigBuilder.BuildPlaybackConfig(eq, "sink", SpatialMode.HeSuVi, null);

        Assert.NotNull(config);
        Assert.DoesNotContain("label = convolver", config);
        Assert.Contains("label = bq_peaking", config);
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
