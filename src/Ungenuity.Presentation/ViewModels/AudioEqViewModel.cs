using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models;
using Ungenuity.Presentation.Services;

namespace Ungenuity.Presentation.ViewModels;

public sealed partial class AudioEqViewModel : ObservableObject, IDisposable
{
    private static readonly TimeSpan DefaultDebounceDelay = TimeSpan.FromMilliseconds(120);

    private readonly IAudioEndpointService _audioEndpointService;
    private readonly IProfileApplierService _profileApplier;
    private readonly IUiDispatcher _dispatcher;
    private readonly TimeSpan _eqDebounceDelay;
    private readonly Lock _debounceGate = new();

    private CancellationTokenSource? _eqDebounceCts;
    private string? _playbackEndpointId;
    private bool _suppressEndpointWrites;
    private bool _suppressDspWrites;
    private bool _disposed;

    public AudioEqViewModel(
        IAudioEndpointService audioEndpointService,
        IProfileApplierService profileApplier,
        IUiDispatcher dispatcher,
        TimeSpan? eqDebounceDelay = null)
    {
        _audioEndpointService = audioEndpointService ?? throw new ArgumentNullException(nameof(audioEndpointService));
        _profileApplier = profileApplier ?? throw new ArgumentNullException(nameof(profileApplier));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _eqDebounceDelay = eqDebounceDelay ?? DefaultDebounceDelay;

        Bands = new ObservableCollection<EqBandViewModel>(
            EqProfile.DefaultBandFrequenciesHz.Select(freq =>
            {
                var bandVm = new EqBandViewModel(freq);
                bandVm.GainChanged += OnBandGainChanged;
                return bandVm;
            }));

        PlaybackEndpointName = "Headset playback endpoint not detected";
        UpdateEffectivePreamp();
    }

    public ObservableCollection<EqBandViewModel> Bands { get; }

    public Func<(SpatialMode Mode, string? HeSuViWavPath)>? SpatialContextProvider { get; set; }

    public Func<bool>? IsHardwareEqActiveProvider { get; set; }

    public Func<EqProfile, CancellationToken, Task>? HardwareEqProfileSync { get; set; }

    public Action<string, string, bool>? StatusReporter { get; set; }

    public Action<string>? ApoMissingReporter { get; set; }

    [ObservableProperty]
    public partial double PlaybackVolumePercent { get; set; }

    [ObservableProperty]
    public partial bool IsPlaybackMuted { get; set; }

    [ObservableProperty]
    public partial string PlaybackEndpointName { get; set; }

    [ObservableProperty]
    public partial bool HasPlaybackEndpoint { get; set; }

    [ObservableProperty]
    public partial double ManualPreampDb { get; set; }

    [ObservableProperty]
    public partial bool IsEqBypassed { get; set; }

    [ObservableProperty]
    public partial double EffectivePreampDb { get; set; }

    public bool IsEqActive => !IsEqBypassed;

    public string ManualPreampDisplay =>
        string.Create(CultureInfo.InvariantCulture, $"{(ManualPreampDb >= 0.0 ? "+" : string.Empty)}{ManualPreampDb:0.0} dB");

    public string EffectivePreampDisplay =>
        string.Create(CultureInfo.InvariantCulture, $"{(EffectivePreampDb >= 0.0 ? "+" : string.Empty)}{EffectivePreampDb:0.0} dB");

    public async Task<AudioEndpointInfo?> RefreshPlaybackEndpointAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed)
        {
            return null;
        }

        AudioEndpointInfo? endpoint = await _audioEndpointService
            .FindHeadsetPlaybackEndpointAsync(cancellationToken)
            .ConfigureAwait(false);

        if (endpoint is null)
        {
            await _dispatcher.InvokeAsync(() =>
            {
                _suppressEndpointWrites = true;
                try
                {
                    _playbackEndpointId = null;
                    HasPlaybackEndpoint = false;
                    PlaybackEndpointName = "Headset playback endpoint not detected";
                }
                finally
                {
                    _suppressEndpointWrites = false;
                }
            }).ConfigureAwait(false);
            return null;
        }

        float volumeScalar = await _audioEndpointService
            .GetMasterVolumeAsync(endpoint.Id, cancellationToken)
            .ConfigureAwait(false);
        bool muted = await _audioEndpointService
            .GetMuteAsync(endpoint.Id, cancellationToken)
            .ConfigureAwait(false);

        await _dispatcher.InvokeAsync(() =>
        {
            _suppressEndpointWrites = true;
            try
            {
                _playbackEndpointId = endpoint.Id;
                HasPlaybackEndpoint = true;
                PlaybackEndpointName = endpoint.FriendlyName;
                PlaybackVolumePercent = Math.Round(Math.Clamp(volumeScalar, 0.0f, 1.0f) * 100.0, 1);
                IsPlaybackMuted = muted;
            }
            finally
            {
                _suppressEndpointWrites = false;
            }
        }).ConfigureAwait(false);

        return endpoint;
    }

    public void HandleVolumeChanged(AudioVolumeChangedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        if (_disposed || e.IsCapture || string.IsNullOrWhiteSpace(_playbackEndpointId))
        {
            return;
        }

        if (!string.Equals(e.EndpointId, _playbackEndpointId, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _dispatcher.Invoke(() =>
        {
            _suppressEndpointWrites = true;
            try
            {
                PlaybackVolumePercent = Math.Round(Math.Clamp(e.MasterVolumeScalar, 0.0f, 1.0f) * 100.0, 1);
                IsPlaybackMuted = e.Muted;
            }
            finally
            {
                _suppressEndpointWrites = false;
            }
        });
    }

    public void LoadFromProfile(EqProfile eqProfile, bool isEqBypassed = false)
    {
        ArgumentNullException.ThrowIfNull(eqProfile);

        CancelPendingDebounce();

        _suppressDspWrites = true;
        try
        {
            ManualPreampDb = Math.Clamp(eqProfile.PreampDb, -12.0, 12.0);
            IsEqBypassed = isEqBypassed;
            var gainsByFrequency = eqProfile.Bands.ToDictionary(b => b.FrequencyHz, b => b.GainDb);

            foreach (EqBandViewModel band in Bands)
            {
                double gain = gainsByFrequency.TryGetValue(band.FrequencyHz, out double found) ? found : 0.0;
                band.SetGainSilently(gain);
            }

            UpdateEffectivePreamp();
        }
        finally
        {
            _suppressDspWrites = false;
        }
    }

    public EqProfile ToEqProfile(string profileName)
    {
        string name = string.IsNullOrWhiteSpace(profileName) ? "Custom" : profileName.Trim();
        return new EqProfile(
            Name: name,
            PreampDb: Math.Round(ManualPreampDb, 2),
            Bands: [.. Bands.Select(b => new EqBand(b.FrequencyHz, Math.Round(b.GainDb, 2)))]);
    }

    [RelayCommand]
    private void TogglePlaybackMute()
    {
        IsPlaybackMuted = !IsPlaybackMuted;
    }

    [RelayCommand]
    private void NudgePreampDown()
    {
        ManualPreampDb = Math.Clamp(Math.Round((ManualPreampDb - 0.5) * 2.0, MidpointRounding.AwayFromZero) / 2.0, -12.0, 12.0);
    }

    [RelayCommand]
    private void NudgePreampUp()
    {
        ManualPreampDb = Math.Clamp(Math.Round((ManualPreampDb + 0.5) * 2.0, MidpointRounding.AwayFromZero) / 2.0, -12.0, 12.0);
    }

    [RelayCommand]
    private async Task ResetFlatAsync()
    {
        CancelPendingDebounce();

        _suppressDspWrites = true;
        try
        {
            ManualPreampDb = 0.0;
            IsEqBypassed = false;
            foreach (EqBandViewModel band in Bands)
            {
                band.SetGainSilently(0.0);
            }

            UpdateEffectivePreamp();
        }
        finally
        {
            _suppressDspWrites = false;
        }

        await ApplyPlaybackDspNowAsync().ConfigureAwait(false);
    }

    public Task FlushPendingEqAsync(bool syncHardwareEq = true)
    {
        CancelPendingDebounce();
        return ApplyPlaybackDspNowAsync(syncHardwareEq: syncHardwareEq);
    }

    partial void OnPlaybackVolumePercentChanged(double value)
    {
        double clamped = Math.Clamp(value, 0.0, 100.0);
        if (Math.Abs(clamped - value) > 1e-6)
        {
            PlaybackVolumePercent = clamped;
            return;
        }

        if (_suppressEndpointWrites || string.IsNullOrWhiteSpace(_playbackEndpointId))
        {
            return;
        }

        string endpointId = _playbackEndpointId;
        float scalar = (float)(clamped / 100.0);
        _ = SetMasterVolumeSafeAsync(endpointId, scalar);
    }

    partial void OnIsPlaybackMutedChanged(bool value)
    {
        if (_suppressEndpointWrites || string.IsNullOrWhiteSpace(_playbackEndpointId))
        {
            return;
        }

        string endpointId = _playbackEndpointId;
        _ = SetMuteSafeAsync(endpointId, value);
    }

    partial void OnManualPreampDbChanged(double value)
    {
        double clamped = Math.Clamp(value, -12.0, 12.0);
        if (Math.Abs(clamped - value) > 1e-6)
        {
            ManualPreampDb = clamped;
            return;
        }

        OnPropertyChanged(nameof(ManualPreampDisplay));
        UpdateEffectivePreamp();

        if (!_suppressDspWrites)
        {
            ScheduleDebouncedPlaybackApply();
        }
    }

    partial void OnIsEqBypassedChanged(bool value)
    {
        OnPropertyChanged(nameof(IsEqActive));
        UpdateEffectivePreamp();

        if (!_suppressDspWrites)
        {
            CancelPendingDebounce();
            _ = ApplyPlaybackDspNowAsync();
        }
    }

    private void OnBandGainChanged(object? sender, EventArgs e)
    {
        UpdateEffectivePreamp();

        if (!_suppressDspWrites)
        {
            ScheduleDebouncedPlaybackApply();
        }
    }

    private void UpdateEffectivePreamp()
    {
        if (IsEqBypassed)
        {
            EffectivePreampDb = 0.0;
        }
        else
        {
            double maxPositive = Bands.Count > 0 ? Math.Max(0.0, Bands.Max(b => b.GainDb)) : 0.0;
            EffectivePreampDb = Math.Round(ManualPreampDb - maxPositive, 2);
        }

        OnPropertyChanged(nameof(EffectivePreampDisplay));
    }

    private void ScheduleDebouncedPlaybackApply()
    {
        if (_disposed)
        {
            return;
        }

        CancellationTokenSource cts;
        lock (_debounceGate)
        {
            _eqDebounceCts?.Cancel();
            _eqDebounceCts?.Dispose();
            _eqDebounceCts = new CancellationTokenSource();
            cts = _eqDebounceCts;
        }

        _ = DebouncedApplyAsync(cts.Token);
    }

    private async Task DebouncedApplyAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (_eqDebounceDelay > TimeSpan.Zero)
            {
                await Task.Delay(_eqDebounceDelay, cancellationToken).ConfigureAwait(false);
            }

            if (cancellationToken.IsCancellationRequested || _disposed)
            {
                return;
            }

            await ApplyPlaybackDspNowAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer slider movement.
        }
    }

    private async Task ApplyPlaybackDspNowAsync(
        CancellationToken cancellationToken = default,
        bool syncHardwareEq = true)
    {
        (SpatialMode spatialMode, string? heSuViWavPath) = SpatialContextProvider?.Invoke() ?? (SpatialMode.Off, null);
        bool hardwareEqActive = IsHardwareEqActiveProvider?.Invoke() == true;
        EqProfile activeProfile = ToEqProfile("Active");

        DspApplyResult result = await _profileApplier
            .ApplyPlaybackDspAsync(
                activeProfile,
                spatialMode,
                heSuViWavPath,
                IsEqBypassed || hardwareEqActive,
                cancellationToken)
            .ConfigureAwait(false);

        if (!result.Succeeded)
        {
            if (result.IsApoMissing)
            {
                _dispatcher.Invoke(() => ApoMissingReporter?.Invoke(result.RequiredFeatureName ?? "Software EQ"));
            }
            else
            {
                ReportStatus(
                    "PC Audio DSP Write Failed",
                    result.ErrorMessage ?? "Unable to write playback EQ config. Ensure the DSP config folder is writable.",
                    isError: true);
            }
        }

        if (syncHardwareEq && hardwareEqActive && HardwareEqProfileSync is not null)
        {
            EqProfile hwProfile = IsEqBypassed ? EqProfile.CreateFlat("Active") : activeProfile;
            await HardwareEqProfileSync(hwProfile, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task SetMasterVolumeSafeAsync(string endpointId, float scalar)
    {
        try
        {
            await _audioEndpointService.SetMasterVolumeAsync(endpointId, scalar).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException or InvalidCastException or ObjectDisposedException)
        {
            ReportStatus("Playback Volume Error", ex.Message, isError: true);
        }
    }

    private async Task SetMuteSafeAsync(string endpointId, bool muted)
    {
        try
        {
            await _audioEndpointService.SetMuteAsync(endpointId, muted).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException or InvalidCastException or ObjectDisposedException)
        {
            ReportStatus("Playback Mute Error", ex.Message, isError: true);
        }
    }

    private void ReportStatus(string title, string message, bool isError) =>
        _dispatcher.Invoke(() => StatusReporter?.Invoke(title, message, isError));

    private void CancelPendingDebounce()
    {
        lock (_debounceGate)
        {
            _eqDebounceCts?.Cancel();
            _eqDebounceCts?.Dispose();
            _eqDebounceCts = null;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        CancelPendingDebounce();

        foreach (EqBandViewModel band in Bands)
        {
            band.GainChanged -= OnBandGainChanged;
        }
    }
}
