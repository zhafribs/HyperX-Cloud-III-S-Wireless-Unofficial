using System.Globalization;
using System.Text;
using Ungenuity.Core.Models;

namespace Ungenuity.Audio.Linux;

/// <summary>
/// Builds standalone PipeWire filter-chain configs that are launched with <c>pipewire -c &lt;file&gt;</c>.
/// The generated server registers a virtual sink/source in the user's main PipeWire session.
/// </summary>
public static class LinuxPipeWireConfigBuilder
{
    public const string PlaybackVirtualSinkName = "effect_input.hyprx_playback";
    public const string PlaybackVirtualOutputName = "effect_output.hyprx_playback";
    public const string MicVirtualSourceName = "hyprx_mic";
    public const string MicCaptureStreamName = "capture.hyprx_mic";

    private const double ZeroEpsilon = 1e-4;
    private const double PlaybackQ = 1.0;
    private const double MicShelfQ = 0.707;
    private const double MicPeakQ = 1.0;

    /// <summary>
    /// Returns a complete filter-chain config for the playback side, or <c>null</c> when no processing is needed.
    /// </summary>
    public static string? BuildPlaybackConfig(
        EqProfile eqProfile,
        string? targetSinkName,
        SpatialMode spatialMode = SpatialMode.Off,
        string? heSuViWavPath = null)
    {
        ArgumentNullException.ThrowIfNull(eqProfile);

        if (string.IsNullOrWhiteSpace(targetSinkName))
        {
            return null;
        }

        double maxPositiveBandDb = eqProfile.Bands.Count > 0
            ? Math.Max(0.0, eqProfile.Bands.Max(b => b.GainDb))
            : 0.0;
        double effectivePreampDb = eqProfile.PreampDb - maxPositiveBandDb;
        bool hasPreamp = Math.Abs(effectivePreampDb) >= ZeroEpsilon;
        bool hasBands = eqProfile.Bands.Any(b => Math.Abs(b.GainDb) >= ZeroEpsilon);
        string? resolvedHeSuViPath = string.IsNullOrWhiteSpace(heSuViWavPath)
            ? null
            : ResolveHeSuViWavPath(heSuViWavPath!);
        bool useHeSuVi = spatialMode == SpatialMode.HeSuVi &&
            resolvedHeSuViPath is not null &&
            File.Exists(resolvedHeSuViPath);

        if (useHeSuVi)
        {
            return BuildHeSuViPlaybackConfig(
                eqProfile,
                targetSinkName,
                resolvedHeSuViPath!,
                effectivePreampDb,
                hasPreamp);
        }

        if (!hasPreamp && !hasBands)
        {
            return null;
        }

        var nodes = new List<string>();
        var links = new List<string>();
        string? previousNode = null;

        if (hasPreamp)
        {
            double mult = Math.Pow(10.0, effectivePreampDb / 20.0);
            nodes.Add(
                $"          {{ type = builtin name = preamp label = linear control = {{ \"Mult\" = {F(effectivePreampDb, mult)} \"Add\" = 0.0 }} }}");
            previousNode = "preamp";
        }

        for (int i = 0; i < eqProfile.Bands.Count; i++)
        {
            EqBand band = eqProfile.Bands[i];
            if (Math.Abs(band.GainDb) < ZeroEpsilon)
            {
                continue;
            }

            string nodeName = $"band{i}";
            nodes.Add(
                $"          {{ type = builtin name = {nodeName} label = bq_peaking control = {{ \"Freq\" = {F(band.FrequencyHz)} \"Q\" = {F(PlaybackQ)} \"Gain\" = {F(band.GainDb)} }} }}");

            if (previousNode is not null)
            {
                links.Add($"            {{ output = \"{previousNode}:Out\" input = \"{nodeName}:In\" }}");
            }

            previousNode = nodeName;
        }

        return BuildServerConfig(
            description: "HyperX Cloud III S Playback DSP (HyprX)",
            mediaName: "HyperX Cloud III S Playback DSP",
            nodes: nodes,
            links: links,
            audioChannels: 2,
            audioPosition: "[ FL FR ]",
            rate: null,
            captureProps:
            [
                $"node.name = \"{PlaybackVirtualSinkName}\"",
                "media.class = \"Audio/Sink\"",
                "audio.channels = 2",
                "audio.position = [ FL FR ]",
            ],
            playbackProps:
            [
                $"node.name = \"{PlaybackVirtualOutputName}\"",
                "node.passive = true",
                "audio.channels = 2",
                "audio.position = [ FL FR ]",
                $"target.object = \"{Escape(targetSinkName)}\"",
            ]);
    }

    /// <summary>
    /// Returns a complete filter-chain config for the capture side, or <c>null</c> when no processing is needed.
    /// </summary>
    public static string? BuildMicConfig(
        MicDspSettings settings,
        string? targetSourceName,
        string? rnNoisePluginPath)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (string.IsNullOrWhiteSpace(targetSourceName))
        {
            return null;
        }

        bool hasHighPass = settings.HighPassEnabled;
        bool hasLow = Math.Abs(settings.LowGainDb) >= ZeroEpsilon;
        bool hasMid = Math.Abs(settings.MidGainDb) >= ZeroEpsilon;
        bool hasHigh = Math.Abs(settings.HighGainDb) >= ZeroEpsilon;
        bool hasGain = Math.Abs(settings.GainDb) >= ZeroEpsilon;
        bool hasRnNoise = settings.RnNoiseEnabled;

        if (!hasHighPass && !hasLow && !hasMid && !hasHigh && !hasGain && !hasRnNoise)
        {
            return null;
        }

        if (hasRnNoise && (string.IsNullOrWhiteSpace(rnNoisePluginPath) || !File.Exists(rnNoisePluginPath)))
        {
            throw new InvalidOperationException(
                "RNNoise noise suppression is enabled but the librnnoise_ladspa plugin was not found. " +
                "Install the rnnoise-plugin package or set HYPRX_RNNOISE_PLUGIN.");
        }

        var nodes = new List<string>();
        var links = new List<string>();
        string? previousNode = null;
        string previousOutputPort = "Out";

        void Append(string name, string nodeDefinition, string inputPort, string outputPort)
        {
            nodes.Add(nodeDefinition);
            if (previousNode is not null)
            {
                links.Add($"            {{ output = \"{previousNode}:{previousOutputPort}\" input = \"{name}:{inputPort}\" }}");
            }

            previousNode = name;
            previousOutputPort = outputPort;
        }

        if (hasRnNoise)
        {
            Append(
                "rnnoise",
                $"          {{ type = ladspa name = rnnoise plugin = \"{Escape(rnNoisePluginPath!)}\" label = noise_suppressor_mono control = {{ \"VAD Threshold (%)\" = 50.0 \"VAD Grace Period (ms)\" = 500 \"Retroactive VAD Grace (ms)\" = 100 }} }}",
                inputPort: "Input",
                outputPort: "Output");
        }

        if (hasHighPass)
        {
            double cutoff = Math.Clamp(settings.HighPassHz, 20.0, 1000.0);
            Append(
                "highpass",
                $"          {{ type = builtin name = highpass label = bq_highpass control = {{ \"Freq\" = {F(cutoff)} \"Q\" = {F(MicShelfQ)} }} }}",
                inputPort: "In",
                outputPort: "Out");
        }

        if (hasLow)
        {
            Append(
                "lowShelf",
                $"          {{ type = builtin name = lowShelf label = bq_lowshelf control = {{ \"Freq\" = {F(MicDspSettings.LowBandFrequencyHz)} \"Q\" = {F(MicShelfQ)} \"Gain\" = {F(settings.LowGainDb)} }} }}",
                inputPort: "In",
                outputPort: "Out");
        }

        if (hasMid)
        {
            Append(
                "midPeak",
                $"          {{ type = builtin name = midPeak label = bq_peaking control = {{ \"Freq\" = {F(MicDspSettings.MidBandFrequencyHz)} \"Q\" = {F(MicPeakQ)} \"Gain\" = {F(settings.MidGainDb)} }} }}",
                inputPort: "In",
                outputPort: "Out");
        }

        if (hasHigh)
        {
            Append(
                "highShelf",
                $"          {{ type = builtin name = highShelf label = bq_highshelf control = {{ \"Freq\" = {F(MicDspSettings.HighBandFrequencyHz)} \"Q\" = {F(MicShelfQ)} \"Gain\" = {F(settings.HighGainDb)} }} }}",
                inputPort: "In",
                outputPort: "Out");
        }

        if (hasGain)
        {
            double mult = Math.Pow(10.0, settings.GainDb / 20.0);
            Append(
                "gain",
                $"          {{ type = builtin name = gain label = linear control = {{ \"Mult\" = {F(settings.GainDb, mult)} \"Add\" = 0.0 }} }}",
                inputPort: "In",
                outputPort: "Out");
        }

        return BuildServerConfig(
            description: "HyperX Cloud III S Microphone DSP (HyprX)",
            mediaName: "HyperX Cloud III S Microphone DSP",
            nodes: nodes,
            links: links,
            audioChannels: 1,
            audioPosition: "[ MONO ]",
            rate: 48000,
            captureProps:
            [
                $"node.name = \"{MicCaptureStreamName}\"",
                "node.passive = true",
                "audio.channels = 1",
                "audio.position = [ MONO ]",
                "audio.rate = 48000",
                $"target.object = \"{Escape(targetSourceName)}\"",
            ],
            playbackProps:
            [
                $"node.name = \"{MicVirtualSourceName}\"",
                "media.class = \"Audio/Source\"",
                "audio.channels = 1",
                "audio.position = [ MONO ]",
                "audio.rate = 48000",
            ]);
    }

    internal static string ResolveHeSuViWavPath(string path)
    {
        string expanded = ExpandHeSuViUserPath(path);
        if (File.Exists(expanded))
        {
            return expanded;
        }

        string? bundled = LinuxAudioEnvironment.ResolveBundledHrirPath(Path.GetFileName(expanded));
        return bundled ?? expanded;
    }

    private static string ExpandHeSuViUserPath(string path)
    {
        string trimmed = path.Trim();
        if (trimmed == "~")
        {
            return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        }

        if (trimmed.StartsWith("~/", StringComparison.Ordinal) || trimmed.StartsWith("~\\", StringComparison.Ordinal))
        {
            return Path.GetFullPath(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                trimmed[2..]));
        }

        return Path.GetFullPath(trimmed);
    }

    private static string BuildHeSuViPlaybackConfig(
        EqProfile eqProfile,
        string targetSinkName,
        string fullWavPath,
        double effectivePreampDb,
        bool hasPreamp)
    {
        var nodes = new List<string>
        {
            "          { type = builtin label = copy name = copyFL }",
            "          { type = builtin label = copy name = copyFR }",
            "          { type = builtin label = copy name = copyFC }",
            "          { type = builtin label = copy name = copyLFE }",
            "          { type = builtin label = copy name = copyRL }",
            "          { type = builtin label = copy name = copyRR }",
            "          { type = builtin label = copy name = copySL }",
            "          { type = builtin label = copy name = copySR }",
        };

        // 14-channel HeSuVi HRIR layout, matching PipeWire's sink-virtual-surround-7.1-hesuvi.conf.
        (string Name, int Channel)[] convolvers =
        [
            ("convFL_L", 0),
            ("convFL_R", 1),
            ("convSL_L", 2),
            ("convSL_R", 3),
            ("convRL_L", 4),
            ("convRL_R", 5),
            ("convFC_L", 6),
            ("convFR_R", 7),
            ("convFR_L", 8),
            ("convSR_R", 9),
            ("convSR_L", 10),
            ("convRR_R", 11),
            ("convRR_L", 12),
            ("convFC_R", 13),
            ("convLFE_L", 6),
            ("convLFE_R", 13),
        ];

        string escapedWavPath = Escape(fullWavPath);
        foreach ((string name, int channel) in convolvers)
        {
            nodes.Add(
                $"          {{ type = builtin label = convolver name = {name} config = {{ filename = \"{escapedWavPath}\" channel = {channel} }} }}");
        }

        nodes.Add("          { type = builtin label = mixer name = mixL }");
        nodes.Add("          { type = builtin label = mixer name = mixR }");

        var links = new List<string>
        {
            "            { output = \"copyFL:Out\" input = \"convFL_L:In\" }",
            "            { output = \"copyFL:Out\" input = \"convFL_R:In\" }",
            "            { output = \"copySL:Out\" input = \"convSL_L:In\" }",
            "            { output = \"copySL:Out\" input = \"convSL_R:In\" }",
            "            { output = \"copyRL:Out\" input = \"convRL_L:In\" }",
            "            { output = \"copyRL:Out\" input = \"convRL_R:In\" }",
            "            { output = \"copyFC:Out\" input = \"convFC_L:In\" }",
            "            { output = \"copyFR:Out\" input = \"convFR_R:In\" }",
            "            { output = \"copyFR:Out\" input = \"convFR_L:In\" }",
            "            { output = \"copySR:Out\" input = \"convSR_R:In\" }",
            "            { output = \"copySR:Out\" input = \"convSR_L:In\" }",
            "            { output = \"copyRR:Out\" input = \"convRR_R:In\" }",
            "            { output = \"copyRR:Out\" input = \"convRR_L:In\" }",
            "            { output = \"copyFC:Out\" input = \"convFC_R:In\" }",
            "            { output = \"copyLFE:Out\" input = \"convLFE_L:In\" }",
            "            { output = \"copyLFE:Out\" input = \"convLFE_R:In\" }",
            "            { output = \"convFL_L:Out\" input = \"mixL:In 1\" }",
            "            { output = \"convFL_R:Out\" input = \"mixR:In 1\" }",
            "            { output = \"convSL_L:Out\" input = \"mixL:In 2\" }",
            "            { output = \"convSL_R:Out\" input = \"mixR:In 2\" }",
            "            { output = \"convRL_L:Out\" input = \"mixL:In 3\" }",
            "            { output = \"convRL_R:Out\" input = \"mixR:In 3\" }",
            "            { output = \"convFC_L:Out\" input = \"mixL:In 4\" }",
            "            { output = \"convFC_R:Out\" input = \"mixR:In 4\" }",
            "            { output = \"convFR_R:Out\" input = \"mixR:In 5\" }",
            "            { output = \"convFR_L:Out\" input = \"mixL:In 5\" }",
            "            { output = \"convSR_R:Out\" input = \"mixR:In 6\" }",
            "            { output = \"convSR_L:Out\" input = \"mixL:In 6\" }",
            "            { output = \"convRR_R:Out\" input = \"mixR:In 7\" }",
            "            { output = \"convRR_L:Out\" input = \"mixL:In 7\" }",
            "            { output = \"convLFE_R:Out\" input = \"mixR:In 8\" }",
            "            { output = \"convLFE_L:Out\" input = \"mixL:In 8\" }",
        };

        string outLeft = AppendPostSpatialEq(eqProfile, nodes, links, "L", "mixL:Out", effectivePreampDb, hasPreamp);
        string outRight = AppendPostSpatialEq(eqProfile, nodes, links, "R", "mixR:Out", effectivePreampDb, hasPreamp);

        return BuildServerConfig(
            description: "HyperX Cloud III S HeSuVi 7.1 Surround (HyprX)",
            mediaName: "HyperX Cloud III S HeSuVi 7.1 Surround",
            nodes: nodes,
            links: links,
            audioChannels: null,
            audioPosition: null,
            rate: null,
            captureProps:
            [
                $"node.name = \"{PlaybackVirtualSinkName}\"",
                "media.class = \"Audio/Sink\"",
                "audio.channels = 8",
                "audio.position = [ FL FR FC LFE RL RR SL SR ]",
            ],
            playbackProps:
            [
                $"node.name = \"{PlaybackVirtualOutputName}\"",
                "node.passive = true",
                "audio.channels = 2",
                "audio.position = [ FL FR ]",
                $"target.object = \"{Escape(targetSinkName)}\"",
            ],
            graphInputs: ["copyFL:In", "copyFR:In", "copyFC:In", "copyLFE:In", "copyRL:In", "copyRR:In", "copySL:In", "copySR:In"],
            graphOutputs: [outLeft, outRight]);
    }

    private static string AppendPostSpatialEq(
        EqProfile eqProfile,
        List<string> nodes,
        List<string> links,
        string channelSuffix,
        string startPort,
        double effectivePreampDb,
        bool hasPreamp)
    {
        string previousPort = startPort;
        string? lastNodeName = null;

        void Append(string nodeName, string nodeDefinition)
        {
            nodes.Add(nodeDefinition);
            links.Add($"            {{ output = \"{previousPort}\" input = \"{nodeName}:In\" }}");
            previousPort = $"{nodeName}:Out";
            lastNodeName = nodeName;
        }

        if (hasPreamp)
        {
            double mult = Math.Pow(10.0, effectivePreampDb / 20.0);
            Append(
                $"postPre{channelSuffix}",
                $"          {{ type = builtin name = postPre{channelSuffix} label = linear control = {{ \"Mult\" = {F(effectivePreampDb, mult)} \"Add\" = 0.0 }} }}");
        }

        for (int i = 0; i < eqProfile.Bands.Count; i++)
        {
            EqBand band = eqProfile.Bands[i];
            if (Math.Abs(band.GainDb) < ZeroEpsilon)
            {
                continue;
            }

            string nodeName = $"postBand{i}{channelSuffix}";
            Append(
                nodeName,
                $"          {{ type = builtin name = {nodeName} label = bq_peaking control = {{ \"Freq\" = {F(band.FrequencyHz)} \"Q\" = {F(PlaybackQ)} \"Gain\" = {F(band.GainDb)} }} }}");
        }

        return lastNodeName is null ? startPort : $"{lastNodeName}:Out";
    }

    private static string BuildServerConfig(
        string description,
        string mediaName,
        IReadOnlyList<string> nodes,
        IReadOnlyList<string> links,
        int? audioChannels,
        string? audioPosition,
        int? rate,
        IReadOnlyList<string> captureProps,
        IReadOnlyList<string> playbackProps,
        IReadOnlyList<string>? graphInputs = null,
        IReadOnlyList<string>? graphOutputs = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Generated by HyperX Cloud III S Wireless - Unofficial. Do not edit.");
        sb.AppendLine("context.modules = [");
        sb.AppendLine("  { name = libpipewire-module-protocol-native }");
        sb.AppendLine("  { name = libpipewire-module-client-node }");
        sb.AppendLine("  { name = libpipewire-module-adapter }");
        sb.AppendLine("  { name = libpipewire-module-metadata }");
        sb.AppendLine("  { name = libpipewire-module-filter-chain");
        sb.AppendLine("    args = {");
        sb.AppendLine($"      node.description = \"{Escape(description)}\"");
        sb.AppendLine($"      media.name = \"{Escape(mediaName)}\"");
        sb.AppendLine("      filter.graph = {");
        sb.AppendLine("        nodes = [");
        foreach (string node in nodes)
        {
            sb.AppendLine(node);
        }

        sb.AppendLine("        ]");
        if (links.Count > 0)
        {
            sb.AppendLine("        links = [");
            foreach (string link in links)
            {
                sb.AppendLine(link);
            }

            sb.AppendLine("        ]");
        }

        if (graphInputs is { Count: > 0 })
        {
            sb.AppendLine($"        inputs = [ {string.Join(" ", graphInputs.Select(p => $"\"{p}\""))} ]");
        }

        if (graphOutputs is { Count: > 0 })
        {
            sb.AppendLine($"        outputs = [ {string.Join(" ", graphOutputs.Select(p => $"\"{p}\""))} ]");
        }

        sb.AppendLine("      }");

        if (audioChannels.HasValue && !string.IsNullOrWhiteSpace(audioPosition))
        {
            sb.AppendLine($"      audio.channels = {audioChannels.Value}");
            sb.AppendLine($"      audio.position = {audioPosition}");
        }

        if (rate.HasValue)
        {
            sb.AppendLine($"      audio.rate = {rate.Value}");
        }

        AppendProps(sb, "      capture.props = {", captureProps);
        AppendProps(sb, "      playback.props = {", playbackProps);
        sb.AppendLine("    }");
        sb.AppendLine("  }");
        sb.AppendLine("]");
        sb.AppendLine("context.objects = []");
        sb.AppendLine("context.exec = []");
        return sb.ToString();
    }

    private static void AppendProps(StringBuilder sb, string header, IReadOnlyList<string> props)
    {
        sb.AppendLine(header);
        foreach (string prop in props)
        {
            sb.AppendLine($"        {prop}");
        }

        sb.AppendLine("      }");
    }

    private static string F(double value, double? alternate = null)
    {
        double v = alternate ?? value;
        if (Math.Abs(v) < 1e-9)
        {
            return "0.0";
        }

        return v.ToString("0.######", CultureInfo.InvariantCulture);
    }

    private static string Escape(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);
}
