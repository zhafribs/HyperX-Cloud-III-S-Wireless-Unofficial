using Ungenuity.Audio.Linux;

namespace Ungenuity.Linux.Tests;

public sealed class PipeWireEndpointParserTests
{
    private const string SinksJson = """
    [
      {
        "index": 60,
        "name": "alsa_output.pci-0000_00_1f.3.analog-stereo",
        "description": "Built-in Audio Analog Stereo",
        "mute": false,
        "volume": { "front-left": { "value_percent": "35%" }, "front-right": { "value_percent": "35%" } }
      },
      {
        "index": 61,
        "name": "alsa_output.usb-HP__Inc_HyperX_Cloud_III_S_Wireless_C1V5190586-00.analog-stereo",
        "description": "HyperX Cloud III S Wireless Analog Stereo",
        "mute": true,
        "volume": { "front-left": { "value_percent": "72%" }, "front-right": { "value_percent": "72%" } }
      }
    ]
    """;

    private const string SourcesJson = """
    [
      {
        "index": 70,
        "name": "alsa_output.usb-HP__Inc_HyperX_Cloud_III_S_Wireless_C1V5190586-00.analog-stereo.monitor",
        "description": "Monitor of HyperX Cloud III S Wireless Analog Stereo",
        "mute": false,
        "volume": { "front-left": { "value_percent": "100%" } }
      },
      {
        "index": 71,
        "name": "alsa_input.usb-HP__Inc_HyperX_Cloud_III_S_Wireless_C1V5190586-00.mono-fallback",
        "description": "HyperX Cloud III S Wireless Mono",
        "mute": false,
        "volume": { "mono": { "value_percent": "64%" } }
      },
      {
        "index": 72,
        "name": "alsa_input.usb-EMEET_SmartCam.analog-stereo",
        "description": "EMEET SmartCam Analog Stereo",
        "mute": false,
        "volume": { "front-left": { "value_percent": "100%" } }
      }
    ]
    """;

    [Fact]
    public void ParseSinks_ReadsVolumeMuteAndDefault()
    {
        var endpoints = PipeWireEndpointParser.Parse(SinksJson, isCapture: false, "alsa_output.pci-0000_00_1f.3.analog-stereo");

        Assert.Equal(2, endpoints.Count);
        Assert.True(endpoints[0].IsDefault);
        Assert.False(endpoints[1].IsDefault);
        Assert.Equal(0.35f, endpoints[0].VolumeScalar, precision: 3);
        Assert.True(endpoints[1].IsMuted);
        Assert.Equal(0.72f, endpoints[1].VolumeScalar, precision: 3);
    }

    [Fact]
    public void FindHeadsetEndpoint_MatchesCloudIIISWirelessByDescriptionAndNodeName()
    {
        var sinks = PipeWireEndpointParser.Parse(SinksJson, isCapture: false);
        PipeWireEndpoint? matched = PipeWireEndpointParser.FindHeadsetEndpoint(sinks, "HyperX Cloud III S", isCapture: false);

        Assert.NotNull(matched);
        Assert.StartsWith("alsa_output.usb-HP__Inc_HyperX_Cloud_III_S_Wireless", matched.Name);
        Assert.Equal("HyperX Cloud III S Wireless Analog Stereo", matched.Description);
    }

    [Fact]
    public void ParseSources_ExcludesMonitorSources()
    {
        var sources = PipeWireEndpointParser.Parse(SourcesJson, isCapture: true);

        Assert.Equal(2, sources.Count);
        Assert.DoesNotContain(sources, s => s.IsMonitor);
        Assert.DoesNotContain(sources, s => s.Name.EndsWith(".monitor", StringComparison.Ordinal));
    }

    [Fact]
    public void FindHeadsetEndpoint_FindsMonoCaptureEndpoint()
    {
        var sources = PipeWireEndpointParser.Parse(SourcesJson, isCapture: true);
        PipeWireEndpoint? matched = PipeWireEndpointParser.FindHeadsetEndpoint(sources, "HyperX Cloud III S", isCapture: true);

        Assert.NotNull(matched);
        Assert.EndsWith(".mono-fallback", matched.Name);
        Assert.Equal(0.64f, matched.VolumeScalar, precision: 3);
    }

    [Fact]
    public void Parse_InvalidJsonReturnsEmpty()
    {
        Assert.Empty(PipeWireEndpointParser.Parse("not json", isCapture: false));
        Assert.Empty(PipeWireEndpointParser.Parse("", isCapture: false));
    }
}
