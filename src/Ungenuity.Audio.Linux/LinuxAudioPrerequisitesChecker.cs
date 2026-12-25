using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models;

namespace Ungenuity.Audio.Linux;

/// <summary>
/// Reports whether the Linux PipeWire audio pipeline and its optional RNNoise plugin are available.
/// </summary>
public sealed class LinuxAudioPrerequisitesChecker : IAudioPrerequisitesChecker
{
    public AudioDiagnosticStatus Check()
    {
        string? pipewirePath = LinuxAudioEnvironment.PipewirePath;
        string? pactlPath = LinuxAudioEnvironment.PactlPath;
        string? rnNoisePath = LinuxAudioEnvironment.ResolveRnNoisePlugin();
        bool engineAvailable = !string.IsNullOrWhiteSpace(pipewirePath) && !string.IsNullOrWhiteSpace(pactlPath);

        var warnings = new List<string>();
        if (!engineAvailable)
        {
            warnings.Add(
                "PipeWire host audio tools were not found. Install PipeWire, WirePlumber and the PulseAudio compatibility tools " +
                "to enable software EQ, microphone DSP and endpoint volume control.");
        }

        if (rnNoisePath is null)
        {
            warnings.Add(
                "RNNoise LADSPA plugin was not found. Install rnnoise-plugin to enable AI microphone noise suppression.");
        }

        string installPath = engineAvailable
            ? "PipeWire (pipewire + pactl)"
            : "PipeWire not found";

        return new AudioDiagnosticStatus(
            IsEqualizerApoInstalled: engineAvailable,
            EqualizerApoInstallPath: installPath,
            HasMasterConfigIncludes: engineAvailable,
            IsRnNoisePluginInstalled: rnNoisePath is not null,
            RnNoisePluginPath: rnNoisePath,
            IsSoundVolumeViewAvailable: engineAvailable,
            SoundVolumeViewPath: engineAvailable ? "PipeWire native" : null,
            Warnings: warnings,
            EngineDisplayName: "PipeWire");
    }
}
