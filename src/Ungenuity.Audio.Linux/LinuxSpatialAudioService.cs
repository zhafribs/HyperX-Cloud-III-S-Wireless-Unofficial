using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models;

namespace Ungenuity.Audio.Linux;

/// <summary>
/// Spatial audio on Linux is not available yet. Windows Sonic / DTS Headphone:X are OS-level
/// Windows audio effects and have no Linux equivalent in this backend.
/// </summary>
public sealed class LinuxSpatialAudioService : ISpatialAudioService
{
    private const string UnsupportedMessage =
        "Spatial virtualization (DTS Headphone:X / Windows Sonic) is Windows-only. " +
        "The Linux backend currently keeps spatial audio Off.";

    public void SetAudioTarget(HeadsetAudioTarget audioTarget)
    {
        ArgumentNullException.ThrowIfNull(audioTarget);
    }

    public void SetResolvedPlaybackEndpoint(AudioEndpointInfo? playbackEndpoint)
    {
    }

    public Task<SpatialMode> GetActiveModeAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(SpatialMode.Off);

    public Task<SpatialSwitchResult> SetModeAsync(SpatialMode mode, CancellationToken cancellationToken = default)
    {
        SpatialSwitchResult result = mode == SpatialMode.Off
            ? new SpatialSwitchResult(Succeeded: true, RequestedMode: SpatialMode.Off)
            : new SpatialSwitchResult(Succeeded: false, RequestedMode: mode, ErrorMessage: UnsupportedMessage);

        return Task.FromResult(result);
    }

    public Task<IReadOnlyList<SpatialMode>> GetAvailableModesAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<SpatialMode>>([SpatialMode.Off]);
}
