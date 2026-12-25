using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ungenuity.Core.Capabilities;
using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models;
using Ungenuity.Core.Models.Shortcuts;
using Ungenuity.Presentation.Services;

namespace Ungenuity.Presentation.ViewModels;

public enum EqStatusKind
{
    ApoActive,
    HardwareEq,
    Bypassed,
    ApoInactive,
}

public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private static readonly TimeSpan DriverConnectTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ProfileApplyTimeout = TimeSpan.FromSeconds(12);

    private readonly IProfileStore _profileStore;
    private readonly IAudioEndpointService _audioEndpointService;
    private readonly IProfileApplierService _profileApplier;
    private readonly IUiDispatcher _dispatcher;
    private readonly Func<IReadOnlyList<UserProfile>> _defaultProfilesFactory;
    private readonly IHeadsetDriverDiscovery? _driverDiscovery;
    private readonly IPlatformShellService? _platformShell;
    private readonly Lock _driverStateGate = new();

    private readonly IHeadsetDriver _injectedDriver;
    private IHeadsetDriver _activeDriver;
    private bool _ownsActiveDriver;
    private HeadsetConnectionState _lastObservedConnectionState;
    private string? _lastResolvedPlaybackEndpointId;
    private string? _lastResolvedCaptureEndpointId;

    private static readonly HashSet<string> ProfileTrackedProperties = new(StringComparer.Ordinal)
    {
        nameof(AudioEqViewModel.ManualPreampDb),
        nameof(AudioEqViewModel.IsEqBypassed),
        nameof(SpatialAudioViewModel.SelectedMode),
        nameof(SpatialAudioViewModel.HeSuViWavPath),
        nameof(MicrophoneViewModel.RnNoiseEnabled),
        nameof(MicrophoneViewModel.RnnoiseChunkData),
        nameof(MicrophoneViewModel.HighPassEnabled),
        nameof(MicrophoneViewModel.HighPassHz),
        nameof(MicrophoneViewModel.LowGainDb),
        nameof(MicrophoneViewModel.MidGainDb),
        nameof(MicrophoneViewModel.HighGainDb),
        nameof(MicrophoneViewModel.GainDb),
        nameof(DeviceDiagnosticsViewModel.SidetoneEnabled),
        nameof(DeviceDiagnosticsViewModel.SidetoneUiPercent),
        nameof(DeviceDiagnosticsViewModel.AutoPowerOffMinutes),
        nameof(DeviceDiagnosticsViewModel.VoicePromptsEnabled),
        nameof(DeviceDiagnosticsViewModel.HardwareEqEnabled),
    };

    private bool _suppressProfileSwitch;
    private bool _suppressDirtyTracking;
    private bool _isWindowVisible;
    private int? _microphoneTabIndex;
    private string? _lastNotifiedMissingApoFeature;
    private bool _initialized;
    private bool _disposed;

    public MainViewModel(
        IHeadsetDriver activeDriver,
        IProfileStore profileStore,
        IAudioEndpointService audioEndpointService,
        IProfileApplierService profileApplier,
        IUiDispatcher dispatcher,
        AudioEqViewModel audioEq,
        SpatialAudioViewModel spatialAudio,
        MicrophoneViewModel microphone,
        DeviceDiagnosticsViewModel deviceDiagnostics,
        Func<IReadOnlyList<UserProfile>>? defaultProfilesFactory = null,
        IHeadsetDriverDiscovery? driverDiscovery = null,
        IPlatformShellService? platformShell = null,
        UpdateViewModel? updates = null,
        IAppSettingsStore? appSettingsStore = null,
        IGlobalShortcutService? globalShortcutService = null,
        IShortcutAudioCueService? shortcutAudioCueService = null)
    {
        _activeDriver = activeDriver ?? throw new ArgumentNullException(nameof(activeDriver));
        _injectedDriver = _activeDriver;
        _profileStore = profileStore ?? throw new ArgumentNullException(nameof(profileStore));
        _audioEndpointService = audioEndpointService ?? throw new ArgumentNullException(nameof(audioEndpointService));
        _profileApplier = profileApplier ?? throw new ArgumentNullException(nameof(profileApplier));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        AudioEq = audioEq ?? throw new ArgumentNullException(nameof(audioEq));
        SpatialAudio = spatialAudio ?? throw new ArgumentNullException(nameof(spatialAudio));
        Microphone = microphone ?? throw new ArgumentNullException(nameof(microphone));
        DeviceDiagnostics = deviceDiagnostics ?? throw new ArgumentNullException(nameof(deviceDiagnostics));
        _defaultProfilesFactory = defaultProfilesFactory ?? UserProfile.CreateDefaultProfiles;
        _driverDiscovery = driverDiscovery;
        _platformShell = platformShell;
        IAppSettingsStore resolvedSettingsStore = appSettingsStore ?? new JsonAppSettingsStore(
            Path.Combine(Path.GetTempPath(), $"ungenuity-noop-settings-{Guid.NewGuid():N}.json"));
        Updates = updates ?? new UpdateViewModel(
            new NoOpUpdateService(),
            resolvedSettingsStore,
            platformShell ?? new NoOpPlatformShellService(),
            dispatcher,
            startupCheckDelay: Timeout.InfiniteTimeSpan);
        Shortcuts = new ShortcutDispatcher(
            globalShortcutService ?? new NoOpGlobalShortcutService(),
            _audioEndpointService,
            resolvedSettingsStore,
            _dispatcher,
            AudioEq,
            SpatialAudio,
            Microphone,
            DeviceDiagnostics,
            shortcutAudioCueService);
        Shortcuts.SettingsChanged += OnShortcutsSettingsChanged;
        CustomKeybinds = new CustomKeybindsViewModel(Shortcuts, DeviceDiagnostics, _dispatcher);
        _lastObservedConnectionState = _activeDriver.ConnectionState;

        Profiles = [];
        TrayProfileItems = [];
        EditableProfileName = string.Empty;
        TrayToolTip = "Cloud III S Control";

        WireChildViewModels();
    }

    public AudioEqViewModel AudioEq { get; }
    public SpatialAudioViewModel SpatialAudio { get; }
    public MicrophoneViewModel Microphone { get; }
    public DeviceDiagnosticsViewModel DeviceDiagnostics { get; }
    public UpdateViewModel Updates { get; }
    public ShortcutDispatcher Shortcuts { get; }
    public CustomKeybindsViewModel CustomKeybinds { get; }

    public bool IsShortcutsSupported => Shortcuts.IsSupported;

    /// <summary>
    /// Runs a Linux compositor/CLI action without depending on Windows keybind bindings.
    /// </summary>
    public Task ExecuteShortcutActionAsync(ShortcutAction action) =>
        _disposed ? Task.CompletedTask : Shortcuts.ExecuteActionAsync(action);

    public bool IsShortcutsEnabled
    {
        get => Shortcuts.IsEnabled;
        set
        {
            if (!value)
            {
                CustomKeybinds.CancelActiveCapture();
            }

            if (Shortcuts.IsEnabled != value)
            {
                Shortcuts.SetEnabled(value);
            }
        }
    }

    public bool ShowSoftwareEqApoNotice =>
        !DeviceDiagnostics.IsEqualizerApoInstalled &&
        ApoRequirementPolicy.IsSoftwareEqRequired(
            AudioEq.ToEqProfile("Active"),
            AudioEq.IsEqBypassed,
            DeviceDiagnostics.HardwareEqEnabled,
            DeviceDiagnostics.Capabilities);

    public bool ShowMicDspApoNotice =>
        !DeviceDiagnostics.IsEqualizerApoInstalled &&
        ApoRequirementPolicy.IsMicDspRequired(Microphone.ToMicDspSettings());

    public ObservableCollection<UserProfile> Profiles { get; }
    public ObservableCollection<ProfileMenuItemViewModel> TrayProfileItems { get; }

    public event EventHandler? RequestShowWindow;
    public event EventHandler? RequestExitApplication;

    [ObservableProperty]
    public partial UserProfile? SelectedProfile { get; set; }

    [ObservableProperty]
    public partial string EditableProfileName { get; set; }

    [ObservableProperty]
    public partial bool IsRenamingProfile { get; set; }

    [ObservableProperty]
    public partial bool HasUnsavedChanges { get; set; }

    [ObservableProperty]
    public partial int SelectedTabIndex { get; set; }

    [ObservableProperty]
    public partial bool IsStatusBannerOpen { get; set; }

    [ObservableProperty]
    public partial string StatusBannerTitle { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string StatusBannerMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsStatusBannerError { get; set; }

    [ObservableProperty]
    public partial string TrayToolTip { get; set; }

    public bool CanDeleteSelectedProfile => Profiles.Count > 1 && SelectedProfile is not null;

    public bool IsNotRenamingProfile => !IsRenamingProfile;

    public EqStatusKind EqStatusKind
    {
        get
        {
            if (AudioEq.IsEqBypassed)
            {
                return EqStatusKind.Bypassed;
            }

            if (DeviceDiagnostics.SupportsHardwareEq &&
                DeviceDiagnostics.HardwareEqEnabled &&
                DeviceDiagnostics.IsConnected)
            {
                return EqStatusKind.HardwareEq;
            }

            if (DeviceDiagnostics.IsEqualizerApoInstalled &&
                DeviceDiagnostics.HasMasterConfigIncludes)
            {
                return EqStatusKind.ApoActive;
            }

            return EqStatusKind.ApoInactive;
        }
    }

    public string EqStatusLabel => EqStatusKind switch
    {
        EqStatusKind.Bypassed => "EQ Bypassed",
        EqStatusKind.HardwareEq => "Hardware EQ",
        EqStatusKind.ApoActive => DeviceDiagnostics.IsPipeWireBackend ? "PipeWire Active" : "APO Active",
        _ => DeviceDiagnostics.IsPipeWireBackend ? "PipeWire Inactive" : "APO Inactive",
    };

    public string SpatialApoStatusLabel => !SpatialAudio.IsHeSuViSelected
        ? "Not Required"
        : DeviceDiagnostics.IsApoReady
            ? "Required · Active"
            : "Required · Inactive";

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed)
        {
            return;
        }

        IReadOnlyList<UserProfile> loadedProfiles = await _profileStore.LoadAllAsync(cancellationToken).ConfigureAwait(false);
        if (loadedProfiles.Count == 0)
        {
            IReadOnlyList<UserProfile> seeded = _defaultProfilesFactory();
            foreach (UserProfile preset in seeded)
            {
                await _profileStore.SaveAsync(preset, cancellationToken).ConfigureAwait(false);
            }

            loadedProfiles = await _profileStore.LoadAllAsync(cancellationToken).ConfigureAwait(false);
        }

        string? activeProfileId = await _profileStore.GetActiveProfileIdAsync(cancellationToken).ConfigureAwait(false);
        UserProfile? initialProfile = loadedProfiles.FirstOrDefault(
            p => string.Equals(p.Id, activeProfileId, StringComparison.OrdinalIgnoreCase))
            ?? loadedProfiles.FirstOrDefault();

        await TryDiscoverPreferredDriverAsync().ConfigureAwait(false);
        ApplyActiveDriverAudioTarget(_activeDriver);
        AttachDriverEvents(_activeDriver);
        _audioEndpointService.EndpointVolumeChanged += OnEndpointVolumeChanged;
        _audioEndpointService.EndpointsChanged += OnEndpointsChanged;

        try
        {
            using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            connectCts.CancelAfter(DriverConnectTimeout);
            await _activeDriver.ConnectAsync(connectCts.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            // Headset may be unplugged at launch or HID access unavailable on host; watcher remains armed or falls back.
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            StartupLogger.Log("Initial headset HID ConnectAsync timed out after 5 seconds.");
        }

        lock (_driverStateGate)
        {
            _lastObservedConnectionState = _activeDriver.ConnectionState;
        }

        await _dispatcher.InvokeAsync(() =>
        {
            _suppressProfileSwitch = true;
            try
            {
                Profiles.Clear();
                foreach (UserProfile profile in loadedProfiles)
                {
                    Profiles.Add(profile);
                }

                SelectedProfile = initialProfile;
                EditableProfileName = initialProfile?.Name ?? string.Empty;
                IsRenamingProfile = false;

                if (initialProfile is not null)
                {
                    LoadProfileIntoViewModels(initialProfile);
                }

                RebuildTrayProfileItems();
                UpdateDriverPresentation();
                DeviceDiagnostics.RefreshDiagnostics();
                UpdateApoRequirementPresentation();
                HasUnsavedChanges = false;
                DeleteProfileCommand.NotifyCanExecuteChanged();
                NotifyEqStatusPresentation();
            }
            finally
            {
                _suppressProfileSwitch = false;
            }
        }).ConfigureAwait(false);

        await RefreshEndpointsAsync(cancellationToken).ConfigureAwait(false);

        if (_activeDriver.ConnectionState == HeadsetConnectionState.Connected)
        {
            await RefreshDriverTelemetryOnConnectedAsync(cancellationToken).ConfigureAwait(false);
        }

        _initialized = true;
        Shortcuts.Initialize();

        if (initialProfile is not null)
        {
            await ApplyProfileAndSurfaceResultAsync(initialProfile, cancellationToken).ConfigureAwait(false);
        }

        Updates.ScheduleStartupUpdateCheck();
    }

    public int? MicrophoneTabIndex
    {
        get => _microphoneTabIndex;
        set
        {
            if (_microphoneTabIndex != value)
            {
                _microphoneTabIndex = value;
                UpdateMicMeterActivation();
            }
        }
    }

    public void OnWindowVisibilityChanged(bool isVisible)
    {
        if (_disposed)
        {
            return;
        }

        _isWindowVisible = isVisible;
        if (!isVisible)
        {
            CustomKeybinds.CancelActiveCapture();
        }

        UpdateMicMeterActivation();
    }

    private void UpdateMicMeterActivation()
    {
        if (_disposed)
        {
            return;
        }

        bool isOnMicTab = !_microphoneTabIndex.HasValue || SelectedTabIndex == _microphoneTabIndex.Value;
        Microphone.SetMeterActive(_isWindowVisible && isOnMicTab);
    }

    [RelayCommand]
    private async Task NewProfileAsync()
    {
        string baseName = "Custom";
        int suffix = 1;
        while (Profiles.Any(p => string.Equals(p.Name, $"{baseName} {suffix}", StringComparison.OrdinalIgnoreCase)))
        {
            suffix++;
        }

        string name = $"{baseName} {suffix}";
        string id = GenerateUniqueId(name);

        var created = new UserProfile(
            Id: id,
            Name: name,
            EqProfile: EqProfile.CreateFlat(name),
            MicDspSettings: MicDspSettings.Default,
            SpatialMode: SpatialMode.Off,
            HeSuViWavPath: null,
            SidetoneEnabled: DeviceDiagnostics.SupportsSidetoneToggle ? false : null,
            SidetoneLevelPercent: DeviceDiagnostics.SupportsSidetoneLevel ? 50 : null,
            AutoPowerOffMinutes: DeviceDiagnostics.SupportsAutoPowerOff ? DeviceDiagnostics.AutoPowerOffMinutes : null,
            VoicePromptsEnabled: DeviceDiagnostics.SupportsVoicePrompts ? DeviceDiagnostics.VoicePromptsEnabled : null,
            HardwareEqEnabled: DeviceDiagnostics.SupportsHardwareEq && DeviceDiagnostics.HasExplicitHardwareEqSelection
                ? DeviceDiagnostics.HardwareEqEnabled
                : null);

        await _profileStore.SaveAsync(created).ConfigureAwait(false);
        await _profileStore.SetActiveProfileIdAsync(created.Id).ConfigureAwait(false);

        await _dispatcher.InvokeAsync(() =>
        {
            _suppressProfileSwitch = true;
            try
            {
                Profiles.Add(created);
                SelectedProfile = created;
                EditableProfileName = created.Name;
                IsRenamingProfile = false;
                LoadProfileIntoViewModels(created);
                RebuildTrayProfileItems();
                HasUnsavedChanges = false;
                DeleteProfileCommand.NotifyCanExecuteChanged();
            }
            finally
            {
                _suppressProfileSwitch = false;
            }
        }).ConfigureAwait(false);

        await ApplyProfileAndSurfaceResultAsync(created).ConfigureAwait(false);
    }

    [RelayCommand]
    private async Task DuplicateProfileAsync()
    {
        if (SelectedProfile is null)
        {
            return;
        }

        UserProfile snapshot = CaptureCurrentProfileSnapshot(SelectedProfile);
        string copyName = $"{snapshot.Name} (Copy)";
        int suffix = 2;
        while (Profiles.Any(p => string.Equals(p.Name, copyName, StringComparison.OrdinalIgnoreCase)))
        {
            copyName = $"{snapshot.Name} (Copy {suffix++})";
        }

        UserProfile duplicated = snapshot with
        {
            Id = GenerateUniqueId(copyName),
            Name = copyName,
            EqProfile = snapshot.EqProfile with { Name = copyName },
        };

        await _profileStore.SaveAsync(duplicated).ConfigureAwait(false);
        await _profileStore.SetActiveProfileIdAsync(duplicated.Id).ConfigureAwait(false);

        await _dispatcher.InvokeAsync(() =>
        {
            _suppressProfileSwitch = true;
            try
            {
                Profiles.Add(duplicated);
                SelectedProfile = duplicated;
                EditableProfileName = duplicated.Name;
                IsRenamingProfile = false;
                LoadProfileIntoViewModels(duplicated);
                RebuildTrayProfileItems();
                HasUnsavedChanges = false;
                DeleteProfileCommand.NotifyCanExecuteChanged();
            }
            finally
            {
                _suppressProfileSwitch = false;
            }
        }).ConfigureAwait(false);

        await ApplyProfileAndSurfaceResultAsync(duplicated).ConfigureAwait(false);
    }

    [RelayCommand]
    private async Task SaveProfileAsync()
    {
        if (SelectedProfile is null)
        {
            return;
        }

        UserProfile updated = CaptureCurrentProfileSnapshot(SelectedProfile);
        await _profileStore.SaveAsync(updated).ConfigureAwait(false);
        await _profileStore.SetActiveProfileIdAsync(updated.Id).ConfigureAwait(false);

        await _dispatcher.InvokeAsync(() =>
        {
            _suppressProfileSwitch = true;
            try
            {
                int index = IndexOfProfile(updated.Id);
                if (index >= 0)
                {
                    Profiles[index] = updated;
                }
                else
                {
                    Profiles.Add(updated);
                }

                SelectedProfile = updated;
                EditableProfileName = updated.Name;
                IsRenamingProfile = false;
                HasUnsavedChanges = false;
                RebuildTrayProfileItems();
                ShowStatusBanner("Profile Saved", $"Saved settings to '{updated.Name}'.", isError: false);
            }
            finally
            {
                _suppressProfileSwitch = false;
            }
        }).ConfigureAwait(false);
    }

    [RelayCommand(CanExecute = nameof(CanDeleteSelectedProfile))]
    private async Task DeleteProfileAsync()
    {
        if (SelectedProfile is null || Profiles.Count <= 1)
        {
            return;
        }

        UserProfile toDelete = SelectedProfile;
        await _profileStore.DeleteAsync(toDelete.Id).ConfigureAwait(false);

        UserProfile? fallback = null;
        await _dispatcher.InvokeAsync(() =>
        {
            _suppressProfileSwitch = true;
            try
            {
                int index = IndexOfProfile(toDelete.Id);
                if (index >= 0)
                {
                    Profiles.RemoveAt(index);
                }

                fallback = Profiles.FirstOrDefault();
                SelectedProfile = fallback;
                EditableProfileName = fallback?.Name ?? string.Empty;
                IsRenamingProfile = false;
                if (fallback is not null)
                {
                    LoadProfileIntoViewModels(fallback);
                }

                RebuildTrayProfileItems();
                HasUnsavedChanges = false;
                DeleteProfileCommand.NotifyCanExecuteChanged();
            }
            finally
            {
                _suppressProfileSwitch = false;
            }
        }).ConfigureAwait(false);

        if (fallback is not null)
        {
            await _profileStore.SetActiveProfileIdAsync(fallback.Id).ConfigureAwait(false);
            await ApplyProfileAndSurfaceResultAsync(fallback).ConfigureAwait(false);
        }
    }

    [RelayCommand]
    private async Task ResetProfileAsync()
    {
        if (SelectedProfile is null)
        {
            return;
        }

        UserProfile? factoryPreset = _defaultProfilesFactory().FirstOrDefault(
            p => string.Equals(p.Id, SelectedProfile.Id, StringComparison.OrdinalIgnoreCase));

        UserProfile resetProfile = factoryPreset is not null
            ? factoryPreset
            : new UserProfile(
                Id: SelectedProfile.Id,
                Name: SelectedProfile.Name,
                EqProfile: EqProfile.CreateFlat(SelectedProfile.Name),
                MicDspSettings: MicDspSettings.Default,
                SpatialMode: SpatialMode.Off,
                HeSuViWavPath: null,
                SidetoneEnabled: DeviceDiagnostics.SupportsSidetoneToggle ? false : null,
                SidetoneLevelPercent: DeviceDiagnostics.SupportsSidetoneLevel ? 50 : null,
                AutoPowerOffMinutes: DeviceDiagnostics.SupportsAutoPowerOff ? DeviceDiagnostics.AutoPowerOffMinutes : null,
                VoicePromptsEnabled: DeviceDiagnostics.SupportsVoicePrompts ? DeviceDiagnostics.VoicePromptsEnabled : null,
                HardwareEqEnabled: DeviceDiagnostics.SupportsHardwareEq && DeviceDiagnostics.HasExplicitHardwareEqSelection
                    ? DeviceDiagnostics.HardwareEqEnabled
                    : null);

        await _profileStore.SaveAsync(resetProfile).ConfigureAwait(false);

        await _dispatcher.InvokeAsync(() =>
        {
            _suppressProfileSwitch = true;
            try
            {
                int index = IndexOfProfile(resetProfile.Id);
                if (index >= 0)
                {
                    Profiles[index] = resetProfile;
                }

                SelectedProfile = resetProfile;
                EditableProfileName = resetProfile.Name;
                IsRenamingProfile = false;
                LoadProfileIntoViewModels(resetProfile);
                RebuildTrayProfileItems();
                HasUnsavedChanges = false;
                ShowStatusBanner("Profile Reset", $"Restored '{resetProfile.Name}' to defaults.", isError: false);
            }
            finally
            {
                _suppressProfileSwitch = false;
            }
        }).ConfigureAwait(false);

        await ApplyProfileAndSurfaceResultAsync(resetProfile).ConfigureAwait(false);
    }

    [RelayCommand]
    private void ToggleRenameProfile()
    {
        if (!IsRenamingProfile)
        {
            EditableProfileName = SelectedProfile?.Name ?? EditableProfileName;
            IsRenamingProfile = true;
        }
        else
        {
            CancelRenameProfile();
        }
    }

    [RelayCommand]
    private void CancelRenameProfile()
    {
        EditableProfileName = SelectedProfile?.Name ?? string.Empty;
        IsRenamingProfile = false;
    }

    [RelayCommand]
    private async Task RevertProfileChangesAsync()
    {
        if (SelectedProfile is null)
        {
            return;
        }

        UserProfile target = SelectedProfile;
        _suppressProfileSwitch = true;
        _suppressDirtyTracking = true;
        try
        {
            EditableProfileName = target.Name;
            IsRenamingProfile = false;
            LoadProfileIntoViewModels(target);
            HasUnsavedChanges = false;
        }
        finally
        {
            _suppressDirtyTracking = false;
            _suppressProfileSwitch = false;
        }

        await ApplyProfileAndSurfaceResultAsync(target).ConfigureAwait(false);
    }

    [RelayCommand]
    private void DismissStatusBanner()
    {
        IsStatusBannerOpen = false;
    }

    [RelayCommand]
    private void NavigateToTab(object? parameter)
    {
        int? tabIndex = parameter switch
        {
            int i => i,
            double d => (int)Math.Round(d),
            string s when int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) => parsed,
            _ => null,
        };

        if (tabIndex is >= 0 and <= 6)
        {
            SelectedTabIndex = tabIndex.Value;
        }
    }

    [RelayCommand]
    private void ShowWindow()
    {
        RequestShowWindow?.Invoke(this, EventArgs.Empty);
        _platformShell?.RequestShowMainWindow();
    }

    [RelayCommand]
    private void ExitApplication()
    {
        RequestExitApplication?.Invoke(this, EventArgs.Empty);
        _platformShell?.RequestExitApplication();
    }

    [RelayCommand]
    private void ToggleShortcutsEnabled()
    {
        IsShortcutsEnabled = !IsShortcutsEnabled;
    }

    private void OnShortcutsSettingsChanged(object? sender, EventArgs e) =>
        _dispatcher.Invoke(() => OnPropertyChanged(nameof(IsShortcutsEnabled)));

    public async Task SelectProfileByIdAsync(string profileId)
    {
        UserProfile? match = Profiles.FirstOrDefault(
            p => string.Equals(p.Id, profileId, StringComparison.OrdinalIgnoreCase));
        if (match is null || ReferenceEquals(match, SelectedProfile))
        {
            return;
        }

        await _dispatcher.InvokeAsync(() => SelectedProfile = match).ConfigureAwait(false);
    }

    partial void OnSelectedTabIndexChanged(int value)
    {
        UpdateMicMeterActivation();
        CustomKeybinds.CancelActiveCapture();
    }

    partial void OnEditableProfileNameChanged(string value) => UpdateHasUnsavedChanges();

    partial void OnIsRenamingProfileChanged(bool value)
    {
        OnPropertyChanged(nameof(IsNotRenamingProfile));
        UpdateHasUnsavedChanges();
    }

    partial void OnSelectedProfileChanged(UserProfile? value)
    {
        DeleteProfileCommand.NotifyCanExecuteChanged();
        if (_suppressProfileSwitch || value is null)
        {
            return;
        }

        _suppressDirtyTracking = true;
        try
        {
            EditableProfileName = value.Name;
            IsRenamingProfile = false;
            LoadProfileIntoViewModels(value);
            RebuildTrayProfileItems();
        }
        finally
        {
            _suppressDirtyTracking = false;
        }

        HasUnsavedChanges = false;
        _ = SwitchToProfileAsync(value);
    }

    private async Task SwitchToProfileAsync(UserProfile profile)
    {
        await _profileStore.SetActiveProfileIdAsync(profile.Id).ConfigureAwait(false);
        await ApplyProfileAndSurfaceResultAsync(profile).ConfigureAwait(false);
    }

    private async Task ApplyProfileAndSurfaceResultAsync(
        UserProfile profile,
        CancellationToken cancellationToken = default)
    {
        using var applyCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        applyCts.CancelAfter(ProfileApplyTimeout);

        ProfileApplyResult result;
        try
        {
            result = await _profileApplier
                .ApplyProfileAsync(profile, _activeDriver, AudioEq.IsEqBypassed, applyCts.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            StartupLogger.LogException("ApplyProfileTimeout", ex);
            await _dispatcher.InvokeAsync(() => ShowStatusBanner(
                "Profile Apply Timed Out",
                "Applying audio or hardware settings took too long and was canceled.",
                isError: true)).ConfigureAwait(false);
            return;
        }

        await _dispatcher.InvokeAsync(() =>
        {
            SpatialAudio.UpdateFromSwitchResult(result.SpatialResult);

            if (!result.DspSucceeded)
            {
                if (result.IsApoMissing)
                {
                    ReportApoMissingOnce(result.RequiredApoFeatureName ?? "Software DSP");
                }
                else
                {
                    ShowStatusBanner(
                        "PC Audio DSP Write Failed",
                        result.DspError ?? "Unable to write DSP configuration files.",
                        isError: true);
                }
            }
            else if (!result.HardwareSucceeded)
            {
                ShowStatusBanner(
                    "Headset Hardware Warning",
                    result.HardwareError ?? "Failed to apply hardware settings to the connected headset.",
                    isError: true);
            }
        }).ConfigureAwait(false);
    }

    private async Task ApplyCurrentProfileSnapshotOnReconnectAsync()
    {
        UserProfile? snapshot = null;
        await _dispatcher.InvokeAsync(() =>
        {
            if (SelectedProfile is not null)
            {
                snapshot = CaptureCurrentProfileSnapshot(SelectedProfile);
            }
        }).ConfigureAwait(false);

        if (snapshot is not null)
        {
            await ApplyProfileAndSurfaceResultAsync(snapshot).ConfigureAwait(false);
        }
    }

    private UserProfile CaptureCurrentProfileSnapshot(UserProfile baseline)
    {
        string targetName = string.IsNullOrWhiteSpace(EditableProfileName)
            ? baseline.Name
            : EditableProfileName.Trim();

        return baseline with
        {
            Name = targetName,
            EqProfile = AudioEq.ToEqProfile(targetName),
            MicDspSettings = Microphone.ToMicDspSettings(),
            SpatialMode = SpatialAudio.SelectedMode,
            HeSuViWavPath = string.IsNullOrWhiteSpace(SpatialAudio.HeSuViWavPath)
                ? null
                : SpatialAudio.HeSuViWavPath.Trim(),
            SidetoneEnabled = DeviceDiagnostics.SupportsSidetoneToggle
                ? DeviceDiagnostics.SidetoneEnabled
                : baseline.SidetoneEnabled,
            SidetoneLevelPercent = DeviceDiagnostics.SupportsSidetoneLevel
                ? DeviceDiagnostics.SidetoneUiPercent
                : baseline.SidetoneLevelPercent,
            AutoPowerOffMinutes = DeviceDiagnostics.SupportsAutoPowerOff
                ? DeviceDiagnostics.AutoPowerOffMinutes
                : baseline.AutoPowerOffMinutes,
            VoicePromptsEnabled = DeviceDiagnostics.SupportsVoicePrompts
                ? DeviceDiagnostics.VoicePromptsEnabled
                : baseline.VoicePromptsEnabled,
            HardwareEqEnabled = DeviceDiagnostics.SupportsHardwareEq &&
                                (baseline.HardwareEqEnabled.HasValue || DeviceDiagnostics.HasExplicitHardwareEqSelection)
                ? DeviceDiagnostics.HardwareEqEnabled
                : baseline.HardwareEqEnabled,
            EqBypassed = AudioEq.IsEqBypassed,
        };
    }

    private void LoadProfileIntoViewModels(UserProfile profile)
    {
        AudioEq.LoadFromProfile(profile.EqProfile, profile.EqBypassed);
        SpatialAudio.LoadFromProfile(profile.SpatialMode, profile.HeSuViWavPath);
        Microphone.LoadFromProfile(profile.MicDspSettings);
        DeviceDiagnostics.LoadFromProfile(profile);
        UpdateApoRequirementPresentation();
        NotifyEqStatusPresentation();
    }

    private void WireChildViewModels()
    {
        AudioEq.SpatialContextProvider = () => (SpatialAudio.SelectedMode, SpatialAudio.HeSuViWavPath);
        AudioEq.IsHardwareEqActiveProvider = IsHardwareEqActiveForConnectedDriver;
        AudioEq.HardwareEqProfileSync = SyncHardwareEqProfileAsync;
        AudioEq.StatusReporter = ShowStatusBanner;
        AudioEq.ApoMissingReporter = ReportApoMissingOnce;
        Microphone.StatusReporter = ShowStatusBanner;
        Microphone.ApoMissingReporter = ReportApoMissingOnce;
        DeviceDiagnostics.StatusReporter = ShowStatusBanner;
        Updates.StatusReporter = ShowStatusBanner;

        AudioEq.PropertyChanged += OnChildSettingPropertyChanged;
        foreach (EqBandViewModel band in AudioEq.Bands)
        {
            band.GainChanged += OnBandGainChanged;
        }

        SpatialAudio.PropertyChanged += OnChildSettingPropertyChanged;
        Microphone.PropertyChanged += OnChildSettingPropertyChanged;
        DeviceDiagnostics.PropertyChanged += OnChildSettingPropertyChanged;

        DeviceDiagnostics.ReconnectRequested = ReconnectHeadsetAsync;
        DeviceDiagnostics.ActiveEqProfileProvider = () => AudioEq.IsEqBypassed
            ? EqProfile.CreateFlat(SelectedProfile?.Name ?? "Active")
            : AudioEq.ToEqProfile(SelectedProfile?.Name ?? "Active");
        DeviceDiagnostics.HardwareEqStateAppliedCallback = () => AudioEq.FlushPendingEqAsync(syncHardwareEq: false);

        SpatialAudio.SpatialSettingsChanged = async (mode, wavPath) =>
        {
            bool needsEndpointRefresh;
            lock (_driverStateGate)
            {
                needsEndpointRefresh = string.IsNullOrWhiteSpace(_lastResolvedPlaybackEndpointId);
            }

            if (needsEndpointRefresh)
            {
                await RefreshEndpointsAsync().ConfigureAwait(false);
            }

            SpatialSwitchResult spatialResult = await _profileApplier
                .ApplySpatialModeAsync(mode)
                .ConfigureAwait(false);

            DspApplyResult dspResult = await _profileApplier
                .ApplyPlaybackDspAsync(
                    AudioEq.ToEqProfile(SelectedProfile?.Name ?? "Active"),
                    mode,
                    wavPath,
                    AudioEq.IsEqBypassed || IsHardwareEqActiveForConnectedDriver())
                .ConfigureAwait(false);

            await _dispatcher.InvokeAsync(() =>
            {
                SpatialAudio.UpdateFromSwitchResult(spatialResult);
                if (!dspResult.Succeeded)
                {
                    if (dspResult.IsApoMissing)
                    {
                        ReportApoMissingOnce(dspResult.RequiredFeatureName ?? "HeSuVi spatial audio");
                    }
                    else
                    {
                        ShowStatusBanner(
                            "PC Audio DSP Write Failed",
                            dspResult.ErrorMessage ?? "Unable to update playback DSP configuration.",
                            isError: true);
                    }
                }
            }).ConfigureAwait(false);
        };
    }

    private async Task ReconnectHeadsetAsync()
    {
        try
        {
            bool driverSwapped = await TryDiscoverPreferredDriverAsync().ConfigureAwait(false);
            if (driverSwapped)
            {
                ApplyActiveDriverAudioTarget(_activeDriver);
                AttachDriverEvents(_activeDriver);
                await _dispatcher.InvokeAsync(() =>
                {
                    Microphone.IsHardwareMicMuted = false;
                    Microphone.IsBoomMicAttached = null;
                    DeviceDiagnostics.UpdateHardwareSidetoneState(null);
                    DeviceDiagnostics.UpdateHardwareSurroundState(null);
                    UpdateDriverPresentation();
                }).ConfigureAwait(false);
            }

            HeadsetConnectionState previousState = _activeDriver.ConnectionState;
            using var connectCts = new CancellationTokenSource(DriverConnectTimeout);
            await _activeDriver.ConnectAsync(connectCts.Token).ConfigureAwait(false);
            await RefreshEndpointsAsync().ConfigureAwait(false);

            await _dispatcher.InvokeAsync(() => UpdateDriverPresentation()).ConfigureAwait(false);

            // If driver was already connected (ConnectAsync was a no-op), still refresh telemetry and re-apply active profile.
            if (previousState == HeadsetConnectionState.Connected &&
                _activeDriver.ConnectionState == HeadsetConnectionState.Connected)
            {
                await RefreshDriverTelemetryOnConnectedAsync().ConfigureAwait(false);
                await ApplyCurrentProfileSnapshotOnReconnectAsync().ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            _dispatcher.Invoke(() =>
            {
                UpdateDriverPresentation();
                ShowStatusBanner("Headset Not Found", ex.Message, isError: true);
            });
        }
        catch (OperationCanceledException)
        {
            _dispatcher.Invoke(() =>
            {
                UpdateDriverPresentation();
                ShowStatusBanner("Headset Connect Timed Out", "Headset HID connection timed out.", isError: true);
            });
        }
    }

    private async Task<bool> RefreshEndpointsAsync(CancellationToken cancellationToken = default)
    {
        AudioEndpointInfo? playback = await AudioEq.RefreshPlaybackEndpointAsync(cancellationToken).ConfigureAwait(false);
        AudioEndpointInfo? capture = await Microphone.RefreshCaptureEndpointAsync(cancellationToken).ConfigureAwait(false);

        _profileApplier.SetResolvedEndpoints(playback, capture);

        string? nextPlaybackId = playback?.Id;
        string? nextCaptureId = capture?.Id;
        lock (_driverStateGate)
        {
            bool changed =
                !string.Equals(_lastResolvedPlaybackEndpointId, nextPlaybackId, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(_lastResolvedCaptureEndpointId, nextCaptureId, StringComparison.OrdinalIgnoreCase);

            _lastResolvedPlaybackEndpointId = nextPlaybackId;
            _lastResolvedCaptureEndpointId = nextCaptureId;
            return changed;
        }
    }

    private void OnDriverConnectionChanged(object? sender, bool connected)
    {
        if (_disposed)
        {
            return;
        }

        HeadsetConnectionState resolvedState = sender is IHeadsetDriver driver
            ? driver.ConnectionState
            : connected
                ? HeadsetConnectionState.Connected
                : HeadsetConnectionState.Disconnected;

        HandleDriverStateTransition(resolvedState);
    }

    private void OnDriverConnectionStateChanged(object? sender, HeadsetConnectionState newState)
    {
        if (_disposed)
        {
            return;
        }

        HandleDriverStateTransition(newState);
    }

    private void HandleDriverStateTransition(HeadsetConnectionState newState)
    {
        HeadsetConnectionState previousState;
        lock (_driverStateGate)
        {
            previousState = _lastObservedConnectionState;
            if (previousState == newState)
            {
                return;
            }

            _lastObservedConnectionState = newState;
        }

        _dispatcher.Invoke(() =>
        {
            if (newState != HeadsetConnectionState.Connected)
            {
                Microphone.IsHardwareMicMuted = false;
                Microphone.IsBoomMicAttached = null;
                DeviceDiagnostics.UpdateBoomMicState(null);
                DeviceDiagnostics.UpdateHardwareSidetoneState(null);
                DeviceDiagnostics.UpdateHardwareSurroundState(null);
            }

            UpdateDriverPresentation();
        });

        if (_initialized && newState != HeadsetConnectionState.Connected &&
            DeviceDiagnostics.SupportsHardwareEq && DeviceDiagnostics.HardwareEqEnabled)
        {
            _ = AudioEq.FlushPendingEqAsync(syncHardwareEq: false);
        }

        if (_initialized && newState == HeadsetConnectionState.Connected)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await RefreshEndpointsAsync().ConfigureAwait(false);
                    await RefreshDriverTelemetryOnConnectedAsync().ConfigureAwait(false);
                    await ApplyCurrentProfileSnapshotOnReconnectAsync().ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    StartupLogger.LogException("DriverReconnectApply", ex);
                }
            });
        }
    }

    private void OnDriverBatteryStatusChanged(object? sender, BatteryStatus status)
    {
        if (_disposed || status is null)
        {
            return;
        }

        _dispatcher.Invoke(() =>
        {
            if (_disposed)
            {
                return;
            }

            DeviceDiagnostics.UpdateBatteryState(status.Percent, status.IsCharging);
            UpdateDriverPresentation();
        });
    }

    private void OnDriverBatteryLevelChanged(object? sender, int percent)
    {
        if (_disposed)
        {
            return;
        }

        _dispatcher.Invoke(() =>
        {
            if (_disposed)
            {
                return;
            }

            DeviceDiagnostics.UpdateBatteryLevel(percent);
            UpdateDriverPresentation();
        });
    }

    private void OnDriverHardwareMicMuteChanged(object? sender, bool muted)
    {
        if (_disposed)
        {
            return;
        }

        _dispatcher.Invoke(() =>
        {
            if (_disposed)
            {
                return;
            }

            Microphone.IsHardwareMicMuted = muted;
            DeviceDiagnostics.UpdateHardwareMicMuteState(muted);
        });
    }

    private void OnDriverBoomMicAttachedChanged(object? sender, bool attached)
    {
        if (_disposed)
        {
            return;
        }

        _dispatcher.Invoke(() =>
        {
            if (_disposed)
            {
                return;
            }

            Microphone.IsBoomMicAttached = attached;
            DeviceDiagnostics.UpdateBoomMicState(attached);
        });
    }

    private void OnDriverSidetoneEnabledChanged(object? sender, bool enabled)
    {
        if (_disposed)
        {
            return;
        }

        _dispatcher.Invoke(() =>
        {
            if (_disposed)
            {
                return;
            }

            DeviceDiagnostics.ApplySidetoneEnabledSilently(enabled);
        });
    }

    private void OnDriverHardwareSidetoneChanged(object? sender, bool enabled)
    {
        if (_disposed)
        {
            return;
        }

        _dispatcher.Invoke(() =>
        {
            if (_disposed)
            {
                return;
            }

            DeviceDiagnostics.UpdateHardwareSidetoneState(enabled);
        });
    }

    private void OnDriverHardwareSurroundChanged(object? sender, bool enabled)
    {
        if (_disposed)
        {
            return;
        }

        _dispatcher.Invoke(() =>
        {
            if (_disposed)
            {
                return;
            }

            DeviceDiagnostics.UpdateHardwareSurroundState(enabled);
        });
    }

    private void OnEndpointVolumeChanged(object? sender, AudioVolumeChangedEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        AudioEq.HandleVolumeChanged(e);
        Microphone.HandleVolumeChanged(e);
    }

    private void OnEndpointsChanged(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                bool endpointsChanged = await RefreshEndpointsAsync().ConfigureAwait(false);

                if (_activeDriver.ConnectionState == HeadsetConnectionState.Disconnected)
                {
                    if (await TryDiscoverPreferredDriverAsync().ConfigureAwait(false))
                    {
                        ApplyActiveDriverAudioTarget(_activeDriver);
                        AttachDriverEvents(_activeDriver);
                        endpointsChanged |= await RefreshEndpointsAsync().ConfigureAwait(false);
                    }

                    try
                    {
                        using var connectCts = new CancellationTokenSource(DriverConnectTimeout);
                        await _activeDriver.ConnectAsync(connectCts.Token).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException or OperationCanceledException)
                    {
                        // Ignore when unrelated endpoints change while headset remains unplugged or busy.
                    }
                }

                if (_initialized && endpointsChanged && (AudioEq.HasPlaybackEndpoint || Microphone.HasCaptureEndpoint))
                {
                    await ApplyCurrentDspSnapshotOnEndpointChangeAsync().ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                StartupLogger.LogException("EndpointsChangedRefresh", ex);
            }
        });
    }

    private void UpdateDriverPresentation()
    {
        DeviceDiagnostics.UpdateDriverState(_activeDriver);
        Microphone.SupportsBoomMicDetection = DeviceDiagnostics.SupportsBoomMicDetection;
        if (!DeviceDiagnostics.IsConnected)
        {
            Microphone.IsBoomMicAttached = null;
        }
        NotifyEqStatusPresentation();

        if (_activeDriver.ConnectionState == HeadsetConnectionState.Connected &&
            DeviceDiagnostics.SupportsBatteryStatus &&
            DeviceDiagnostics.HasBatteryReading)
        {
            string chargingSuffix = DeviceDiagnostics.IsCharging ? ", Charging" : string.Empty;
            TrayToolTip = $"Cloud III S Control — {_activeDriver.DisplayName} ({DeviceDiagnostics.BatteryPercent}%{chargingSuffix})";
            return;
        }

        if (_activeDriver.ConnectionState == HeadsetConnectionState.Standby)
        {
            TrayToolTip = $"Cloud III S Control — {_activeDriver.DisplayName} (Standby)";
            return;
        }

        TrayToolTip = $"Cloud III S Control — {_activeDriver.DisplayName} ({DeviceDiagnostics.ConnectionStatusLabel})";
    }

    private async Task RefreshDriverTelemetryOnConnectedAsync(CancellationToken cancellationToken = default)
    {
        IHeadsetDriver driver = _activeDriver;
        if (driver.ConnectionState != HeadsetConnectionState.Connected)
        {
            return;
        }

        HeadsetCapabilities caps = driver.Capabilities;
        int? batteryPercent = null;
        bool? isCharging = null;
        bool? hardwareMicMuted = null;
        bool? boomMicAttached = null;
        bool? hardwareSidetoneEnabled = null;
        bool? hardwareSurroundEnabled = null;
        bool? sidetoneToggleEnabled = null;
        int? autoPowerOffMinutes = null;
        bool? voicePromptsEnabled = null;
        bool? hardwareEqEnabled = null;

        if (caps.HasFlag(HeadsetCapabilities.BatteryStatus) && driver is IBatteryMonitor batteryMonitor)
        {
            try
            {
                batteryPercent = await batteryMonitor.GetBatteryPercentAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException)
            {
                StartupLogger.LogException("RefreshBatteryPercentTelemetry", ex);
            }

            try
            {
                isCharging = await batteryMonitor.IsChargingAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException)
            {
                StartupLogger.LogException("RefreshBatteryChargingTelemetry", ex);
            }
        }

        if (caps.HasFlag(HeadsetCapabilities.HardwareMicMuteEvents) && driver is IHardwareMicMuteMonitor micMuteMonitor)
        {
            hardwareMicMuted = micMuteMonitor.IsHardwareMicMuted;
        }

        if (caps.HasFlag(HeadsetCapabilities.BoomMicDetection) && driver is IBoomMicMonitor boomMicMonitor)
        {
            boomMicAttached = boomMicMonitor.IsBoomMicAttached;
        }

        if (caps.HasFlag(HeadsetCapabilities.HardwareSidetoneStatus) && driver is IHardwareSidetoneMonitor sidetoneMonitor)
        {
            hardwareSidetoneEnabled = sidetoneMonitor.IsHardwareSidetoneEnabled;
        }

        if (caps.HasFlag(HeadsetCapabilities.HardwareSurroundStatus) && driver is IHardwareSurroundMonitor surroundMonitor)
        {
            hardwareSurroundEnabled = surroundMonitor.IsHardwareSurroundEnabled;
        }

        UserProfile? baseline = SelectedProfile;
        if (caps.HasFlag(HeadsetCapabilities.SidetoneToggle) &&
            driver is ISidetoneControl sidetoneControl &&
            baseline?.SidetoneEnabled is null)
        {
            try
            {
                sidetoneToggleEnabled = await sidetoneControl.GetSidetoneEnabledAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException)
            {
                StartupLogger.LogException("RefreshSidetoneTelemetry", ex);
            }
        }

        if (caps.HasFlag(HeadsetCapabilities.AutoPowerOff) &&
            driver is IAutoPowerOffControl autoPowerOff &&
            baseline?.AutoPowerOffMinutes is null)
        {
            try
            {
                autoPowerOffMinutes = await autoPowerOff.GetAutoPowerOffMinutesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException)
            {
                StartupLogger.LogException("RefreshAutoPowerOffTelemetry", ex);
            }
        }

        if (caps.HasFlag(HeadsetCapabilities.VoicePrompts) &&
            driver is IVoicePromptControl voicePrompts &&
            baseline?.VoicePromptsEnabled is null)
        {
            try
            {
                voicePromptsEnabled = await voicePrompts.GetVoicePromptsEnabledAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException)
            {
                StartupLogger.LogException("RefreshVoicePromptsTelemetry", ex);
            }
        }

        if (caps.HasFlag(HeadsetCapabilities.HardwareEq) &&
            driver is IHardwareEqControl hardwareEq &&
            baseline?.HardwareEqEnabled is null)
        {
            try
            {
                hardwareEqEnabled = await hardwareEq.GetHardwareEqEnabledAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException)
            {
                StartupLogger.LogException("RefreshHardwareEqTelemetry", ex);
            }
        }

        await _dispatcher.InvokeAsync(() =>
        {
            if (_disposed)
            {
                return;
            }

            _suppressDirtyTracking = true;
            try
            {
                if (batteryPercent.HasValue && isCharging.HasValue)
                {
                    DeviceDiagnostics.UpdateBatteryState(batteryPercent.Value, isCharging.Value);
                }
                else if (batteryPercent.HasValue)
                {
                    DeviceDiagnostics.UpdateBatteryLevel(batteryPercent.Value);
                }
                else if (isCharging.HasValue && DeviceDiagnostics.HasBatteryReading)
                {
                    DeviceDiagnostics.UpdateBatteryState(DeviceDiagnostics.BatteryPercent, isCharging.Value);
                }

                if (hardwareMicMuted.HasValue)
                {
                    Microphone.IsHardwareMicMuted = hardwareMicMuted.Value;
                    DeviceDiagnostics.UpdateHardwareMicMuteState(hardwareMicMuted.Value);
                }

                if (boomMicAttached.HasValue)
                {
                    Microphone.IsBoomMicAttached = boomMicAttached.Value;
                    DeviceDiagnostics.UpdateBoomMicState(boomMicAttached.Value);
                }

                if (hardwareSidetoneEnabled.HasValue)
                {
                    DeviceDiagnostics.UpdateHardwareSidetoneState(hardwareSidetoneEnabled.Value);
                }

                if (hardwareSurroundEnabled.HasValue)
                {
                    DeviceDiagnostics.UpdateHardwareSurroundState(hardwareSurroundEnabled.Value);
                }

                if (sidetoneToggleEnabled.HasValue)
                {
                    DeviceDiagnostics.ApplySidetoneEnabledSilently(sidetoneToggleEnabled.Value);
                }

                if (autoPowerOffMinutes.HasValue || voicePromptsEnabled.HasValue || hardwareEqEnabled.HasValue)
                {
                    DeviceDiagnostics.ApplyHardwareTelemetrySilently(
                        autoPowerOffMinutes,
                        voicePromptsEnabled,
                        hardwareEqEnabled);
                }

                UpdateDriverPresentation();
            }
            finally
            {
                _suppressDirtyTracking = false;
            }
        }).ConfigureAwait(false);
    }

    private bool IsHardwareEqActiveForConnectedDriver() =>
        DeviceDiagnostics.SupportsHardwareEq &&
        DeviceDiagnostics.HardwareEqEnabled &&
        _activeDriver.ConnectionState == HeadsetConnectionState.Connected;

    private async Task SyncHardwareEqProfileAsync(EqProfile eqProfile, CancellationToken cancellationToken)
    {
        if (!IsHardwareEqActiveForConnectedDriver())
        {
            return;
        }

        HardwareApplyResult result = await _profileApplier
            .ApplyHardwareStateAsync(
                _activeDriver,
                sidetoneEnabled: null,
                sidetoneUiPercent: null,
                autoPowerOffMinutes: null,
                voicePromptsEnabled: null,
                hardwareEqEnabled: true,
                hardwareEqProfile: eqProfile,
                cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        if (!result.Succeeded)
        {
            _dispatcher.Invoke(() => ShowStatusBanner(
                "Headset Hardware Error",
                result.ErrorMessage ?? "Failed to update on-device hardware EQ curve.",
                isError: true));
        }
    }

    private static bool IsSameDriver(IHeadsetDriver current, IHeadsetDriver candidate) =>
        ReferenceEquals(current, candidate) ||
        (current.GetType() == candidate.GetType() &&
         current.VendorId == candidate.VendorId &&
         current.ProductId == candidate.ProductId);

    private async Task<bool> TryDiscoverPreferredDriverAsync()
    {
        if (_driverDiscovery is null)
        {
            return false;
        }

        IHeadsetDriver? discovered = _driverDiscovery.DiscoverPreferredDriver();
        IHeadsetDriver? previous = null;
        bool previousOwned = false;
        bool disposeUnusedDiscovered = false;

        lock (_driverStateGate)
        {
            if (discovered is null || IsSameDriver(_activeDriver, discovered))
            {
                disposeUnusedDiscovered =
                    discovered is not null &&
                    !ReferenceEquals(discovered, _activeDriver) &&
                    !ReferenceEquals(discovered, _injectedDriver);
            }
            else
            {
                previous = _activeDriver;
                previousOwned = _ownsActiveDriver;
                _activeDriver = discovered;
                _ownsActiveDriver = !ReferenceEquals(discovered, _injectedDriver);
                _lastObservedConnectionState = _activeDriver.ConnectionState;
            }
        }

        if (previous is null)
        {
            if (disposeUnusedDiscovered && discovered is not null)
            {
                try
                {
                    await discovered.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    StartupLogger.LogException("DisposeUnusedDiscoveredDriver", ex);
                }
            }

            return false;
        }

        DetachDriverEvents(previous);
        if (previousOwned)
        {
            try
            {
                await previous.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                StartupLogger.LogException("DisposePreviousDriver", ex);
            }
        }
        else if (previous.ConnectionState != HeadsetConnectionState.Disconnected)
        {
            try
            {
                await previous.DisconnectAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                StartupLogger.LogException("DisconnectPreviousDriver", ex);
            }
        }

        return true;
    }

    private async Task ApplyCurrentDspSnapshotOnEndpointChangeAsync()
    {
        EqProfile? eqProfile = null;
        SpatialMode spatialMode = SpatialMode.Off;
        string? heSuViWavPath = null;
        MicDspSettings? micSettings = null;
        bool eqBypassed = false;

        await _dispatcher.InvokeAsync(() =>
        {
            if (_disposed)
            {
                return;
            }

            eqProfile = AudioEq.ToEqProfile(SelectedProfile?.Name ?? "Active");
            spatialMode = SpatialAudio.SelectedMode;
            heSuViWavPath = string.IsNullOrWhiteSpace(SpatialAudio.HeSuViWavPath)
                ? null
                : SpatialAudio.HeSuViWavPath.Trim();
            micSettings = Microphone.ToMicDspSettings();
            eqBypassed = AudioEq.IsEqBypassed || IsHardwareEqActiveForConnectedDriver();
        }).ConfigureAwait(false);

        if (_disposed || eqProfile is null || micSettings is null)
        {
            return;
        }

        await _profileApplier
            .ApplyPlaybackDspAsync(eqProfile, spatialMode, heSuViWavPath, eqBypassed)
            .ConfigureAwait(false);
        await _profileApplier
            .ApplyMicDspAsync(micSettings)
            .ConfigureAwait(false);
    }

    private void ApplyActiveDriverAudioTarget(IHeadsetDriver driver)
    {
        lock (_driverStateGate)
        {
            _lastResolvedPlaybackEndpointId = null;
            _lastResolvedCaptureEndpointId = null;
        }

        _audioEndpointService.SetAudioTarget(driver.AudioTarget);
        _profileApplier.SetAudioTarget(driver.AudioTarget);
    }

    private void AttachDriverEvents(IHeadsetDriver driver)
    {
        driver.ConnectionChanged += OnDriverConnectionChanged;
        driver.ConnectionStateChanged += OnDriverConnectionStateChanged;

        if (driver is IBatteryMonitor batteryMonitor)
        {
            batteryMonitor.BatteryStatusChanged += OnDriverBatteryStatusChanged;
            batteryMonitor.BatteryLevelChanged += OnDriverBatteryLevelChanged;
        }

        if (driver is IHardwareMicMuteMonitor micMuteMonitor)
        {
            micMuteMonitor.HardwareMicMuteChanged += OnDriverHardwareMicMuteChanged;
        }

        if (driver is IBoomMicMonitor boomMicMonitor)
        {
            boomMicMonitor.BoomMicAttachedChanged += OnDriverBoomMicAttachedChanged;
        }

        if (driver is ISidetoneControl sidetoneControl)
        {
            sidetoneControl.SidetoneEnabledChanged += OnDriverSidetoneEnabledChanged;
        }

        if (driver is IHardwareSidetoneMonitor hardwareSidetoneMonitor)
        {
            hardwareSidetoneMonitor.HardwareSidetoneChanged += OnDriverHardwareSidetoneChanged;
        }

        if (driver is IHardwareSurroundMonitor hardwareSurroundMonitor)
        {
            hardwareSurroundMonitor.HardwareSurroundChanged += OnDriverHardwareSurroundChanged;
        }
    }

    private void DetachDriverEvents(IHeadsetDriver driver)
    {
        driver.ConnectionChanged -= OnDriverConnectionChanged;
        driver.ConnectionStateChanged -= OnDriverConnectionStateChanged;

        if (driver is IBatteryMonitor batteryMonitor)
        {
            batteryMonitor.BatteryStatusChanged -= OnDriverBatteryStatusChanged;
            batteryMonitor.BatteryLevelChanged -= OnDriverBatteryLevelChanged;
        }

        if (driver is IHardwareMicMuteMonitor micMuteMonitor)
        {
            micMuteMonitor.HardwareMicMuteChanged -= OnDriverHardwareMicMuteChanged;
        }

        if (driver is IBoomMicMonitor boomMicMonitor)
        {
            boomMicMonitor.BoomMicAttachedChanged -= OnDriverBoomMicAttachedChanged;
        }

        if (driver is ISidetoneControl sidetoneControl)
        {
            sidetoneControl.SidetoneEnabledChanged -= OnDriverSidetoneEnabledChanged;
        }

        if (driver is IHardwareSidetoneMonitor hardwareSidetoneMonitor)
        {
            hardwareSidetoneMonitor.HardwareSidetoneChanged -= OnDriverHardwareSidetoneChanged;
        }

        if (driver is IHardwareSurroundMonitor hardwareSurroundMonitor)
        {
            hardwareSurroundMonitor.HardwareSurroundChanged -= OnDriverHardwareSurroundChanged;
        }
    }

    private void RebuildTrayProfileItems()
    {
        TrayProfileItems.Clear();
        string? activeId = SelectedProfile?.Id;
        foreach (UserProfile profile in Profiles)
        {
            string capturedId = profile.Id;
            bool isActive = activeId is not null &&
                string.Equals(capturedId, activeId, StringComparison.OrdinalIgnoreCase);

            TrayProfileItems.Add(new ProfileMenuItemViewModel(
                capturedId,
                profile.Name,
                isActive,
                new AsyncRelayCommand(() => SelectProfileByIdAsync(capturedId))));
        }
    }

    private void OnBandGainChanged(object? sender, EventArgs e)
    {
        UpdateHasUnsavedChanges();
        UpdateApoRequirementPresentation();
    }

    private void OnChildSettingPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName) || ProfileTrackedProperties.Contains(e.PropertyName))
        {
            UpdateHasUnsavedChanges();
            UpdateApoRequirementPresentation();
        }

        if (string.IsNullOrEmpty(e.PropertyName) ||
            e.PropertyName is nameof(AudioEqViewModel.IsEqBypassed)
                or nameof(DeviceDiagnosticsViewModel.IsEqualizerApoInstalled)
                or nameof(DeviceDiagnosticsViewModel.HasMasterConfigIncludes)
                or nameof(DeviceDiagnosticsViewModel.HardwareEqEnabled)
                or nameof(DeviceDiagnosticsViewModel.IsConnected)
                or nameof(DeviceDiagnosticsViewModel.Capabilities)
                or nameof(SpatialAudioViewModel.SelectedMode))
        {
            UpdateApoRequirementPresentation();
            NotifyEqStatusPresentation();
        }
    }

    private void UpdateApoRequirementPresentation()
    {
        bool softwareEqNeeded = ApoRequirementPolicy.IsSoftwareEqRequired(
            AudioEq.ToEqProfile("Active"),
            AudioEq.IsEqBypassed,
            DeviceDiagnostics.HardwareEqEnabled,
            DeviceDiagnostics.Capabilities);
        bool micDspNeeded = ApoRequirementPolicy.IsMicDspRequired(Microphone.ToMicDspSettings());
        bool heSuViNeeded = ApoRequirementPolicy.IsHeSuViRequired(SpatialAudio.SelectedMode);
        bool required = softwareEqNeeded || micDspNeeded || heSuViNeeded;

        DeviceDiagnostics.IsApoCurrentlyRequired = required;
        if (DeviceDiagnostics.IsEqualizerApoInstalled || !required)
        {
            _lastNotifiedMissingApoFeature = null;
        }

        OnPropertyChanged(nameof(ShowSoftwareEqApoNotice));
        OnPropertyChanged(nameof(ShowMicDspApoNotice));
    }

    private void ReportApoMissingOnce(string featureName)
    {
        if (DeviceDiagnostics.IsEqualizerApoInstalled)
        {
            return;
        }

        if (string.Equals(_lastNotifiedMissingApoFeature, featureName, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _lastNotifiedMissingApoFeature = featureName;
        string engineName = DeviceDiagnostics.AudioEngineName;
        string message = string.Equals(engineName, "PipeWire", StringComparison.OrdinalIgnoreCase)
            ? $"PipeWire is not available and is needed for {featureName}. Install PipeWire + WirePlumber (with pactl) and make sure the audio service is running."
            : $"Equalizer APO is not installed and is needed for {featureName}. Install Equalizer APO in Settings & Setup to enable this feature.";
        ShowStatusBanner("PC Audio DSP Required", message, isError: false);
    }

    private void NotifyEqStatusPresentation()
    {
        OnPropertyChanged(nameof(EqStatusKind));
        OnPropertyChanged(nameof(EqStatusLabel));
        OnPropertyChanged(nameof(SpatialApoStatusLabel));
    }

    private void UpdateHasUnsavedChanges()
    {
        if (_suppressProfileSwitch || _suppressDirtyTracking || SelectedProfile is null)
        {
            return;
        }

        UserProfile snapshot = CaptureCurrentProfileSnapshot(SelectedProfile);
        HasUnsavedChanges = !AreProfileSettingsEqual(SelectedProfile, snapshot);
    }

    private static bool AreProfileSettingsEqual(UserProfile baseline, UserProfile current)
    {
        if (!string.Equals(baseline.Name, current.Name, StringComparison.Ordinal) ||
            Math.Abs(baseline.EqProfile.PreampDb - current.EqProfile.PreampDb) > 0.01 ||
            baseline.EqProfile.Bands.Count != current.EqProfile.Bands.Count)
        {
            return false;
        }

        for (int i = 0; i < baseline.EqProfile.Bands.Count; i++)
        {
            EqBand expected = baseline.EqProfile.Bands[i];
            EqBand actual = current.EqProfile.Bands[i];
            if (Math.Abs(expected.FrequencyHz - actual.FrequencyHz) > 0.01 ||
                Math.Abs(expected.GainDb - actual.GainDb) > 0.01)
            {
                return false;
            }
        }

        MicDspSettings m1 = baseline.MicDspSettings;
        MicDspSettings m2 = current.MicDspSettings;
        if (m1.RnNoiseEnabled != m2.RnNoiseEnabled ||
            !string.Equals(m1.RnnoiseChunkData ?? string.Empty, m2.RnnoiseChunkData ?? string.Empty, StringComparison.Ordinal) ||
            m1.HighPassEnabled != m2.HighPassEnabled ||
            Math.Abs(m1.HighPassHz - m2.HighPassHz) > 0.5 ||
            Math.Abs(m1.LowGainDb - m2.LowGainDb) > 0.01 ||
            Math.Abs(m1.MidGainDb - m2.MidGainDb) > 0.01 ||
            Math.Abs(m1.HighGainDb - m2.HighGainDb) > 0.01 ||
            Math.Abs(m1.GainDb - m2.GainDb) > 0.01)
        {
            return false;
        }

        return baseline.EqBypassed == current.EqBypassed &&
               baseline.SpatialMode == current.SpatialMode &&
               string.Equals(baseline.HeSuViWavPath ?? string.Empty, current.HeSuViWavPath ?? string.Empty, StringComparison.OrdinalIgnoreCase) &&
               baseline.SidetoneEnabled == current.SidetoneEnabled &&
               baseline.SidetoneLevelPercent == current.SidetoneLevelPercent &&
               baseline.AutoPowerOffMinutes == current.AutoPowerOffMinutes &&
               baseline.VoicePromptsEnabled == current.VoicePromptsEnabled &&
               baseline.HardwareEqEnabled == current.HardwareEqEnabled;
    }

    private void ShowStatusBanner(string title, string message, bool isError)
    {
        StatusBannerTitle = title;
        StatusBannerMessage = message;
        IsStatusBannerError = isError;
        IsStatusBannerOpen = true;
    }

    private int IndexOfProfile(string profileId)
    {
        for (int i = 0; i < Profiles.Count; i++)
        {
            if (string.Equals(Profiles[i].Id, profileId, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    private string GenerateUniqueId(string name)
    {
        string slug = new string(
            name.ToLowerInvariant()
                .Select(c => char.IsLetterOrDigit(c) ? c : '-')
                .ToArray())
            .Trim('-');

        if (string.IsNullOrWhiteSpace(slug))
        {
            slug = "profile";
        }

        string candidate = slug;
        int counter = 2;
        while (Profiles.Any(p => string.Equals(p.Id, candidate, StringComparison.OrdinalIgnoreCase)))
        {
            candidate = $"{slug}-{counter++}";
        }

        return candidate;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        DetachDriverEvents(_activeDriver);
        if (_ownsActiveDriver)
        {
            try
            {
                _ = Task.Run(() => _activeDriver.DisposeAsync().AsTask()).Wait(TimeSpan.FromSeconds(2));
            }
            catch (Exception ex)
            {
                StartupLogger.LogException("DisposeActiveDriver", ex);
            }
        }
        _audioEndpointService.EndpointVolumeChanged -= OnEndpointVolumeChanged;
        _audioEndpointService.EndpointsChanged -= OnEndpointsChanged;

        AudioEq.PropertyChanged -= OnChildSettingPropertyChanged;
        foreach (EqBandViewModel band in AudioEq.Bands)
        {
            band.GainChanged -= OnBandGainChanged;
        }

        SpatialAudio.PropertyChanged -= OnChildSettingPropertyChanged;
        Microphone.PropertyChanged -= OnChildSettingPropertyChanged;
        DeviceDiagnostics.PropertyChanged -= OnChildSettingPropertyChanged;

        Shortcuts.SettingsChanged -= OnShortcutsSettingsChanged;
        CustomKeybinds.Dispose();
        Shortcuts.Dispose();
        Updates.Dispose();
        AudioEq.Dispose();
        Microphone.Dispose();
        DeviceDiagnostics.Dispose();
    }

    private sealed class NoOpPlatformShellService : IPlatformShellService
    {
        public bool SupportsLaunchOnStartup => false;
        public bool IsLaunchOnStartupEnabled() => false;
        public void SetLaunchOnStartupEnabled(bool enabled) { }
    }
}
