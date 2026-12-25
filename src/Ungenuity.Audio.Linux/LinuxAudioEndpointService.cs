using System.Collections.Concurrent;
using System.Diagnostics;
using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models;

namespace Ungenuity.Audio.Linux;

/// <summary>
/// Linux audio endpoint backend backed by PipeWire's PulseAudio-compatible control interface (<c>pactl</c>).
/// </summary>
public sealed class LinuxAudioEndpointService : IAudioEndpointService
{
    private readonly SemaphoreSlim _monitorGate = new(1, 1);
    private readonly ConcurrentDictionary<string, bool> _captureById = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (float Volume, bool Muted)> _lastKnownStates = new(StringComparer.OrdinalIgnoreCase);
    private readonly CancellationTokenSource _monitorCts = new();

    private string _endpointNameToken = "HyperX Cloud III S";
    private Process? _subscribeProcess;
    private Task? _subscribeTask;
    private int _disposed;

    public LinuxAudioEndpointService()
    {
        StartMonitor();
    }

    public event EventHandler<AudioVolumeChangedEventArgs>? EndpointVolumeChanged;

    public event EventHandler? EndpointsChanged;

    public void SetAudioTarget(HeadsetAudioTarget audioTarget)
    {
        ArgumentNullException.ThrowIfNull(audioTarget);
        if (!string.IsNullOrWhiteSpace(audioTarget.EndpointNameToken))
        {
            _endpointNameToken = audioTarget.EndpointNameToken.Trim();
        }
    }

    public async Task<IReadOnlyList<AudioEndpointInfo>> GetPlaybackEndpointsAsync(CancellationToken cancellationToken = default)
    {
        string json = await LinuxPactl.ListSinksJsonAsync(cancellationToken).ConfigureAwait(false);
        string? defaultSink = await LinuxPactl.GetDefaultSinkAsync(cancellationToken).ConfigureAwait(false);
        return PipeWireEndpointParser.Parse(json, isCapture: false, defaultSink)
            .Select(ToEndpointInfo)
            .ToArray();
    }

    public async Task<IReadOnlyList<AudioEndpointInfo>> GetCaptureEndpointsAsync(CancellationToken cancellationToken = default)
    {
        string json = await LinuxPactl.ListSourcesJsonAsync(cancellationToken).ConfigureAwait(false);
        string? defaultSource = await LinuxPactl.GetDefaultSourceAsync(cancellationToken).ConfigureAwait(false);
        return PipeWireEndpointParser.Parse(json, isCapture: true, defaultSource)
            .Select(ToEndpointInfo)
            .ToArray();
    }

    public async Task<AudioEndpointInfo?> FindHeadsetPlaybackEndpointAsync(CancellationToken cancellationToken = default)
    {
        string json = await LinuxPactl.ListSinksJsonAsync(cancellationToken).ConfigureAwait(false);
        string? defaultSink = await LinuxPactl.GetDefaultSinkAsync(cancellationToken).ConfigureAwait(false);
        IReadOnlyList<PipeWireEndpoint> endpoints = PipeWireEndpointParser.Parse(json, isCapture: false, defaultSink);
        PipeWireEndpoint? matched = PipeWireEndpointParser.FindHeadsetEndpoint(endpoints, _endpointNameToken, isCapture: false);
        if (matched is null)
        {
            return null;
        }

        _captureById[matched.Name] = false;
        return ToEndpointInfo(matched);
    }

    public async Task<AudioEndpointInfo?> FindHeadsetCaptureEndpointAsync(CancellationToken cancellationToken = default)
    {
        string json = await LinuxPactl.ListSourcesJsonAsync(cancellationToken).ConfigureAwait(false);
        string? defaultSource = await LinuxPactl.GetDefaultSourceAsync(cancellationToken).ConfigureAwait(false);
        IReadOnlyList<PipeWireEndpoint> endpoints = PipeWireEndpointParser.Parse(json, isCapture: true, defaultSource);
        PipeWireEndpoint? matched = PipeWireEndpointParser.FindHeadsetEndpoint(endpoints, _endpointNameToken, isCapture: true);
        if (matched is null)
        {
            return null;
        }

        _captureById[matched.Name] = true;
        return ToEndpointInfo(matched);
    }

    public async Task<float> GetMasterVolumeAsync(string endpointId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(endpointId);
        PipeWireEndpoint? endpoint = await FindEndpointAsync(endpointId, cancellationToken).ConfigureAwait(false);
        return endpoint?.VolumeScalar ?? 0.0f;
    }

    public async Task SetMasterVolumeAsync(string endpointId, float volumeScalar, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(endpointId);
        bool isCapture = await ResolveIsCaptureAsync(endpointId, cancellationToken).ConfigureAwait(false);
        int percent = (int)Math.Round(Math.Clamp(volumeScalar, 0.0f, 1.0f) * 100.0f);
        string verb = isCapture ? "set-source-volume" : "set-sink-volume";
        LinuxCommandResult result = await LinuxPactl.RunAsync([verb, endpointId, $"{percent}%"], cancellationToken).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            throw new InvalidOperationException($"Failed to set volume for '{endpointId}': {result.StandardError.Trim()}");
        }
    }

    public async Task<bool> GetMuteAsync(string endpointId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(endpointId);
        PipeWireEndpoint? endpoint = await FindEndpointAsync(endpointId, cancellationToken).ConfigureAwait(false);
        return endpoint?.IsMuted ?? false;
    }

    public async Task SetMuteAsync(string endpointId, bool muted, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(endpointId);
        bool isCapture = await ResolveIsCaptureAsync(endpointId, cancellationToken).ConfigureAwait(false);
        string verb = isCapture ? "set-source-mute" : "set-sink-mute";
        LinuxCommandResult result = await LinuxPactl.RunAsync(
            [verb, endpointId, muted ? "1" : "0"],
            cancellationToken).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            throw new InvalidOperationException($"Failed to set mute for '{endpointId}': {result.StandardError.Trim()}");
        }
    }

    public float GetPeakLevel(string endpointId) => 0.0f;

    public float GetHeadsetMicPeakLevel() => 0.0f;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _monitorCts.Cancel();
        _monitorCts.Dispose();

        Process? process = Interlocked.Exchange(ref _subscribeProcess, null);
        if (process is not null)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // Already gone.
            }
            finally
            {
                process.Dispose();
            }
        }

        _monitorGate.Dispose();
    }

    private static AudioEndpointInfo ToEndpointInfo(PipeWireEndpoint endpoint) =>
        new(
            Id: endpoint.Name,
            FriendlyName: endpoint.Description,
            IsDefault: endpoint.IsDefault,
            DeviceInterfaceFriendlyName: endpoint.Description);

    private async Task<PipeWireEndpoint?> FindEndpointAsync(string endpointId, CancellationToken cancellationToken)
    {
        bool isCapture = await ResolveIsCaptureAsync(endpointId, cancellationToken).ConfigureAwait(false);
        string json = isCapture
            ? await LinuxPactl.ListSourcesJsonAsync(cancellationToken).ConfigureAwait(false)
            : await LinuxPactl.ListSinksJsonAsync(cancellationToken).ConfigureAwait(false);
        return PipeWireEndpointParser
            .Parse(json, isCapture)
            .FirstOrDefault(e => string.Equals(e.Name, endpointId, StringComparison.OrdinalIgnoreCase));
    }

    private async Task<bool> ResolveIsCaptureAsync(string endpointId, CancellationToken cancellationToken)
    {
        if (_captureById.TryGetValue(endpointId, out bool isCapture))
        {
            return isCapture;
        }

        if (endpointId.StartsWith("alsa_input", StringComparison.OrdinalIgnoreCase) ||
            endpointId.StartsWith("hyprx_mic", StringComparison.OrdinalIgnoreCase))
        {
            _captureById[endpointId] = true;
            return true;
        }

        if (endpointId.StartsWith("alsa_output", StringComparison.OrdinalIgnoreCase) ||
            endpointId.StartsWith("effect_input", StringComparison.OrdinalIgnoreCase))
        {
            _captureById[endpointId] = false;
            return false;
        }

        // Unknown id: query both source and sink lists.
        string sourcesJson = await LinuxPactl.ListSourcesJsonAsync(cancellationToken).ConfigureAwait(false);
        bool foundInSources = sourcesJson.Contains($"\"name\":\"{endpointId}\"", StringComparison.Ordinal) ||
            sourcesJson.Contains($"\"name\": \"{endpointId}\"", StringComparison.Ordinal);
        _captureById[endpointId] = foundInSources;
        return foundInSources;
    }

    private void StartMonitor()
    {
        try
        {
            string pactlPath = LinuxAudioEnvironment.PactlPath
                ?? throw new InvalidOperationException("pactl not found.");
            var startInfo = new ProcessStartInfo
            {
                FileName = pactlPath,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            startInfo.ArgumentList.Add("subscribe");

            Process? process = Process.Start(startInfo);
            if (process is null)
            {
                return;
            }

            _subscribeProcess = process;
            _subscribeTask = Task.Run(() => ReadSubscribeLoopAsync(process, _monitorCts.Token));
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            // Endpoint changes simply won't be pushed; explicit refresh still works.
        }
    }

    private async Task ReadSubscribeLoopAsync(Process process, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                string? line = await process.StandardOutput.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                if (line is null)
                {
                    break;
                }

                if (line.Contains("Event 'change'", StringComparison.Ordinal) ||
                    line.Contains("Event 'new'", StringComparison.Ordinal) ||
                    line.Contains("Event 'remove'", StringComparison.Ordinal))
                {
                    _ = Task.Run(() => HandleSubscribeEventAsync(cancellationToken), cancellationToken);
                }
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or InvalidOperationException or ObjectDisposedException)
        {
            // Process ended or service disposed.
        }
    }

    private async Task HandleSubscribeEventAsync(CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _disposed) != 0 || !await _monitorGate.WaitAsync(100, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        try
        {
            // Coalesce bursts of subscribe events.
            await Task.Delay(120, cancellationToken).ConfigureAwait(false);

            string sinksJson = await LinuxPactl.ListSinksJsonAsync(cancellationToken).ConfigureAwait(false);
            string sourcesJson = await LinuxPactl.ListSourcesJsonAsync(cancellationToken).ConfigureAwait(false);
            string? defaultSink = await LinuxPactl.GetDefaultSinkAsync(cancellationToken).ConfigureAwait(false);
            string? defaultSource = await LinuxPactl.GetDefaultSourceAsync(cancellationToken).ConfigureAwait(false);

            IReadOnlyList<PipeWireEndpoint> sinks = PipeWireEndpointParser.Parse(sinksJson, isCapture: false, defaultSink);
            IReadOnlyList<PipeWireEndpoint> sources = PipeWireEndpointParser.Parse(sourcesJson, isCapture: true, defaultSource);

            PipeWireEndpoint? playback = PipeWireEndpointParser.FindHeadsetEndpoint(sinks, _endpointNameToken, isCapture: false);
            PipeWireEndpoint? capture = PipeWireEndpointParser.FindHeadsetEndpoint(sources, _endpointNameToken, isCapture: true);

            bool endpointSetChanged = UpdateKnownEndpoint(playback, isCapture: false) |
                                      UpdateKnownEndpoint(capture, isCapture: true);
            if (endpointSetChanged)
            {
                EndpointsChanged?.Invoke(this, EventArgs.Empty);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException or TimeoutException or IOException)
        {
            // Ignore transient pactl failures while PipeWire restarts.
        }
        finally
        {
            _monitorGate.Release();
        }
    }

    private bool UpdateKnownEndpoint(PipeWireEndpoint? endpoint, bool isCapture)
    {
        if (endpoint is null)
        {
            bool removed = false;
            foreach (string key in _lastKnownStates.Keys.ToArray())
            {
                bool knownCapture = _captureById.TryGetValue(key, out bool c) && c == isCapture;
                if (knownCapture && _lastKnownStates.Remove(key))
                {
                    removed = true;
                }
            }

            return removed;
        }

        _captureById[endpoint.Name] = isCapture;
        var state = (endpoint.VolumeScalar, endpoint.IsMuted);
        if (_lastKnownStates.TryGetValue(endpoint.Name, out var last))
        {
            if (Math.Abs(last.Volume - state.VolumeScalar) < 0.005f && last.Muted == state.IsMuted)
            {
                return false;
            }
        }

        _lastKnownStates[endpoint.Name] = state;
        EndpointVolumeChanged?.Invoke(
            this,
            new AudioVolumeChangedEventArgs(
                EndpointId: endpoint.Name,
                IsCapture: isCapture,
                MasterVolumeScalar: endpoint.VolumeScalar,
                Muted: endpoint.IsMuted));
        return false;
    }
}
