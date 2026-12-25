using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models;

namespace Ungenuity.Audio.Linux;

/// <summary>
/// Spatial audio on Linux supports custom HeSuVi convolution through the PipeWire backend.
/// DTS Headphone:X and Windows Sonic are Windows-only OS effects.
/// </summary>
public sealed class LinuxSpatialAudioService : ISpatialAudioService
{
    private const string UnsupportedMessage =
        "DTS Headphone:X and Windows Sonic are Windows-only. On Linux choose HeSuVi and select a 14-channel HeSuVi hrir.wav.";

    private int _activeMode = (int)SpatialMode.Off;

    public void SetAudioTarget(HeadsetAudioTarget audioTarget)
    {
        ArgumentNullException.ThrowIfNull(audioTarget);
    }

    public void SetResolvedPlaybackEndpoint(AudioEndpointInfo? playbackEndpoint)
    {
    }

    public Task<SpatialMode> GetActiveModeAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult((SpatialMode)Volatile.Read(ref _activeMode));

    public Task<SpatialSwitchResult> SetModeAsync(SpatialMode mode, CancellationToken cancellationToken = default)
    {
        if (mode is SpatialMode.Off or SpatialMode.HeSuVi)
        {
            Volatile.Write(ref _activeMode, (int)mode);
            return Task.FromResult(new SpatialSwitchResult(Succeeded: true, RequestedMode: mode));
        }

        return Task.FromResult(new SpatialSwitchResult(Succeeded: false, RequestedMode: mode, ErrorMessage: UnsupportedMessage));
    }

    public Task<IReadOnlyList<SpatialMode>> GetAvailableModesAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<SpatialMode>>([SpatialMode.Off, SpatialMode.HeSuVi]);
}
