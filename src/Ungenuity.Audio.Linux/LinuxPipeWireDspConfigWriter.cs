using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models;

namespace Ungenuity.Audio.Linux;

/// <summary>
/// Linux <see cref="IDspConfigWriter"/> implementation. Translates playback EQ and microphone DSP
/// profiles into PipeWire filter-chain configs and keeps the virtual sink/source processes alive.
/// </summary>
public sealed class LinuxPipeWireDspConfigWriter : IDspConfigWriter, IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly PipeWireFilterProcess _playbackProcess = new(
        displayName: "Playback DSP",
        nodeName: LinuxPipeWireConfigBuilder.PlaybackVirtualSinkName,
        expectCaptureNode: false);
    private readonly PipeWireFilterProcess _micProcess = new(
        displayName: "Microphone DSP",
        nodeName: LinuxPipeWireConfigBuilder.MicVirtualSourceName,
        expectCaptureNode: true);

    private HeadsetAudioTarget _audioTarget = HeadsetAudioTarget.Cloud3SWireless;
    private AudioEndpointInfo? _playbackEndpoint;
    private AudioEndpointInfo? _captureEndpoint;
    private string? _savedDefaultSink;
    private string? _savedDefaultSource;
    private int _disposed;

    private string PlaybackConfigPath => Path.Combine(LinuxAudioEnvironment.ConfigDirectory, "pipewire", "playback.conf");
    private string MicConfigPath => Path.Combine(LinuxAudioEnvironment.ConfigDirectory, "pipewire", "mic.conf");

    public LinuxPipeWireDspConfigWriter()
    {
        // Clean up filter-chain processes left behind if the previous app instance crashed.
        PipeWireFilterProcess.KillOrphanedProcess(PlaybackConfigPath);
        PipeWireFilterProcess.KillOrphanedProcess(MicConfigPath);
    }

    public void SetAudioTarget(HeadsetAudioTarget audioTarget)
    {
        ArgumentNullException.ThrowIfNull(audioTarget);
        lock (_gate)
        {
            _audioTarget = audioTarget;
        }
    }

    public void SetResolvedEndpoints(AudioEndpointInfo? playbackEndpoint, AudioEndpointInfo? captureEndpoint)
    {
        lock (_gate)
        {
            _playbackEndpoint = playbackEndpoint;
            _captureEndpoint = captureEndpoint;
        }
    }

    public void EnsureMasterConfigIncludes()
    {
        // PipeWire configs are standalone filter-chain files; there is no shared master config to include.
    }

    public Task ApplyEqAsync(EqProfile eqProfile, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(eqProfile);
        return ApplyPlaybackInternalAsync(eqProfile, SpatialMode.Off, heSuViWavPath: null, cancellationToken);
    }

    public Task ApplyPlaybackAsync(
        EqProfile eqProfile,
        SpatialMode spatialMode = SpatialMode.Off,
        string? heSuViWavPath = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(eqProfile);
        return ApplyPlaybackInternalAsync(eqProfile, spatialMode, heSuViWavPath, cancellationToken);
    }

    public Task ApplyMicDspAsync(MicDspSettings micSettings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(micSettings);
        return ApplyMicDspInternalAsync(micSettings, cancellationToken);
    }

    public async Task ApplyProfileAsync(UserProfile profile, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);

        EqProfile effectiveEq = profile.EqBypassed
            ? EqProfile.CreateFlat(profile.EqProfile.Name)
            : profile.EqProfile;

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await ApplyPlaybackLockedAsync(effectiveEq, profile.SpatialMode, profile.HeSuViWavPath, cancellationToken)
                .ConfigureAwait(false);
            await ApplyMicDspLockedAsync(profile.MicDspSettings, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            Task.Run(async () =>
            {
                await _playbackProcess.DisposeAsync().ConfigureAwait(false);
                await _micProcess.DisposeAsync().ConfigureAwait(false);
                await RestoreDefaultSinkIfOwnedAsync(CancellationToken.None).ConfigureAwait(false);
                await RestoreDefaultSourceIfOwnedAsync(CancellationToken.None).ConfigureAwait(false);
            }).Wait(TimeSpan.FromSeconds(3));
        }
        catch (Exception ex) when (ex is AggregateException or TimeoutException)
        {
            // Best-effort cleanup on shutdown.
        }
    }

    private async Task ApplyPlaybackInternalAsync(
        EqProfile eqProfile,
        SpatialMode spatialMode,
        string? heSuViWavPath,
        CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await ApplyPlaybackLockedAsync(eqProfile, spatialMode, heSuViWavPath, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task ApplyMicDspInternalAsync(MicDspSettings micSettings, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await ApplyMicDspLockedAsync(micSettings, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task ApplyPlaybackLockedAsync(
        EqProfile eqProfile,
        SpatialMode spatialMode,
        string? heSuViWavPath,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        // Linux spatial virtualization is not implemented yet; EQ still applies.
        _ = spatialMode;
        _ = heSuViWavPath;

        string? targetSink = await ResolveTargetAsync(
            _playbackEndpoint?.Id,
            _audioTarget.EndpointNameToken,
            isCapture: false,
            cancellationToken).ConfigureAwait(false);

        string? config;
        try
        {
            config = LinuxPipeWireConfigBuilder.BuildPlaybackConfig(eqProfile, targetSink, spatialMode, heSuViWavPath);
        }
        catch (InvalidOperationException ex)
        {
            throw new IOException(ex.Message, ex);
        }

        if (config is null)
        {
            await _playbackProcess.StopAsync().ConfigureAwait(false);
            await RestoreDefaultSinkIfOwnedAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        await RememberDefaultSinkAsync(cancellationToken).ConfigureAwait(false);
        await _playbackProcess.StartAsync(PlaybackConfigPath, config, cancellationToken).ConfigureAwait(false);
        await LinuxPactl.SetDefaultSinkAsync(LinuxPipeWireConfigBuilder.PlaybackVirtualSinkName, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task ApplyMicDspLockedAsync(MicDspSettings micSettings, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        string? targetSource = await ResolveTargetAsync(
            _captureEndpoint?.Id,
            _audioTarget.EndpointNameToken,
            isCapture: true,
            cancellationToken).ConfigureAwait(false);

        string? config;
        try
        {
            config = LinuxPipeWireConfigBuilder.BuildMicConfig(
                micSettings,
                targetSource,
                LinuxAudioEnvironment.ResolveRnNoisePlugin());
        }
        catch (InvalidOperationException ex)
        {
            throw new IOException(ex.Message, ex);
        }

        if (config is null)
        {
            await _micProcess.StopAsync().ConfigureAwait(false);
            await RestoreDefaultSourceIfOwnedAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        await RememberDefaultSourceAsync(cancellationToken).ConfigureAwait(false);
        await _micProcess.StartAsync(MicConfigPath, config, cancellationToken).ConfigureAwait(false);
        await LinuxPactl.SetDefaultSourceAsync(LinuxPipeWireConfigBuilder.MicVirtualSourceName, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<string?> ResolveTargetAsync(
        string? resolvedEndpointId,
        string endpointNameToken,
        bool isCapture,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(resolvedEndpointId))
        {
            return resolvedEndpointId;
        }

        try
        {
            string json = isCapture
                ? await LinuxPactl.ListSourcesJsonAsync(cancellationToken).ConfigureAwait(false)
                : await LinuxPactl.ListSinksJsonAsync(cancellationToken).ConfigureAwait(false);
            IReadOnlyList<PipeWireEndpoint> endpoints = PipeWireEndpointParser.Parse(json, isCapture);
            return PipeWireEndpointParser.FindHeadsetEndpoint(endpoints, endpointNameToken, isCapture)?.Name;
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException)
        {
            return null;
        }
    }

    private async Task RememberDefaultSinkAsync(CancellationToken cancellationToken)
    {
        string? current = await LinuxPactl.GetDefaultSinkAsync(cancellationToken).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(current) &&
            !string.Equals(current, LinuxPipeWireConfigBuilder.PlaybackVirtualSinkName, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(current, LinuxPipeWireConfigBuilder.PlaybackVirtualOutputName, StringComparison.OrdinalIgnoreCase))
        {
            _savedDefaultSink = current;
        }
    }

    private async Task RememberDefaultSourceAsync(CancellationToken cancellationToken)
    {
        string? current = await LinuxPactl.GetDefaultSourceAsync(cancellationToken).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(current) &&
            !string.Equals(current, LinuxPipeWireConfigBuilder.MicVirtualSourceName, StringComparison.OrdinalIgnoreCase))
        {
            _savedDefaultSource = current;
        }
    }

    private async Task RestoreDefaultSinkIfOwnedAsync(CancellationToken cancellationToken)
    {
        try
        {
            string? current = await LinuxPactl.GetDefaultSinkAsync(cancellationToken).ConfigureAwait(false);
            if (string.Equals(current, LinuxPipeWireConfigBuilder.PlaybackVirtualSinkName, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(current, LinuxPipeWireConfigBuilder.PlaybackVirtualOutputName, StringComparison.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrWhiteSpace(_savedDefaultSink))
                {
                    await LinuxPactl.SetDefaultSinkAsync(_savedDefaultSink, cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException)
        {
            // Best-effort restore.
        }
        finally
        {
            _savedDefaultSink = null;
        }
    }

    private async Task RestoreDefaultSourceIfOwnedAsync(CancellationToken cancellationToken)
    {
        try
        {
            string? current = await LinuxPactl.GetDefaultSourceAsync(cancellationToken).ConfigureAwait(false);
            if (string.Equals(current, LinuxPipeWireConfigBuilder.MicVirtualSourceName, StringComparison.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrWhiteSpace(_savedDefaultSource))
                {
                    await LinuxPactl.SetDefaultSourceAsync(_savedDefaultSource, cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException)
        {
            // Best-effort restore.
        }
        finally
        {
            _savedDefaultSource = null;
        }
    }
}
