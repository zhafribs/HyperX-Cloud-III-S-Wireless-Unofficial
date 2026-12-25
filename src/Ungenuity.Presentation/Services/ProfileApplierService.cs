using Ungenuity.Core.Capabilities;
using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models;

namespace Ungenuity.Presentation.Services;

public sealed class ProfileApplierService : IProfileApplierService
{
    private readonly IDspConfigWriter _dspConfigWriter;
    private readonly ISpatialAudioService _spatialAudioService;
    private readonly IAudioPrerequisitesChecker? _prerequisitesChecker;

    public ProfileApplierService(
        IDspConfigWriter dspConfigWriter,
        ISpatialAudioService spatialAudioService,
        IAudioPrerequisitesChecker? prerequisitesChecker = null)
    {
        _dspConfigWriter = dspConfigWriter ?? throw new ArgumentNullException(nameof(dspConfigWriter));
        _spatialAudioService = spatialAudioService ?? throw new ArgumentNullException(nameof(spatialAudioService));
        _prerequisitesChecker = prerequisitesChecker;
    }

    private bool IsEqualizerApoInstalled() =>
        _prerequisitesChecker is null || _prerequisitesChecker.Check().IsEqualizerApoInstalled;

    private string GetAudioEngineName() =>
        _prerequisitesChecker?.Check().EngineDisplayName ?? "Equalizer APO";

    public void SetAudioTarget(HeadsetAudioTarget audioTarget)
    {
        ArgumentNullException.ThrowIfNull(audioTarget);
        _dspConfigWriter.SetAudioTarget(audioTarget);
        _spatialAudioService.SetAudioTarget(audioTarget);
    }

    public void SetResolvedEndpoints(AudioEndpointInfo? playbackEndpoint, AudioEndpointInfo? captureEndpoint)
    {
        _dspConfigWriter.SetResolvedEndpoints(playbackEndpoint, captureEndpoint);
        _spatialAudioService.SetResolvedPlaybackEndpoint(playbackEndpoint);
    }

    public async Task<ProfileApplyResult> ApplyProfileAsync(
        UserProfile profile,
        IHeadsetDriver? driver,
        bool? eqBypassed = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);

        bool effectiveEqBypassed = eqBypassed ?? profile.EqBypassed;
        HeadsetCapabilities driverCapabilities = driver?.Capabilities ?? HeadsetCapabilities.None;
        bool hardwareEqActive = profile.HardwareEqEnabled == true &&
            driver is not null &&
            driver.ConnectionState == HeadsetConnectionState.Connected &&
            driverCapabilities.HasFlag(HeadsetCapabilities.HardwareEq);

        bool flattenSoftwareEq = effectiveEqBypassed || hardwareEqActive;
        UserProfile effectiveDspProfile = flattenSoftwareEq
            ? profile with { EqProfile = EqProfile.CreateFlat(profile.EqProfile.Name), EqBypassed = effectiveEqBypassed }
            : profile with { EqBypassed = false };

        bool dspSucceeded = true;
        string? dspError = null;
        bool isApoMissing = false;
        string? requiredApoFeature = null;

        if (!IsEqualizerApoInstalled())
        {
            bool apoRequired = ApoRequirementPolicy.IsApoRequired(profile, driverCapabilities, effectiveEqBypassed);
            if (apoRequired)
            {
                requiredApoFeature = ApoRequirementPolicy.DescribeRequiredApoFeature(profile, driverCapabilities, effectiveEqBypassed) ?? "Software DSP";
                dspSucceeded = false;
                isApoMissing = true;
                dspError = $"{GetAudioEngineName()} is required for {requiredApoFeature}.";
            }
        }
        else
        {
            try
            {
                await _dspConfigWriter.ApplyProfileAsync(effectiveDspProfile, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                dspSucceeded = false;
                dspError = ex.Message;
            }
        }

        SpatialSwitchResult spatialResult = await _spatialAudioService
            .SetModeAsync(effectiveDspProfile.SpatialMode, cancellationToken)
            .ConfigureAwait(false);

        EqProfile hardwareEqProfile = effectiveEqBypassed
            ? EqProfile.CreateFlat(profile.EqProfile.Name)
            : profile.EqProfile;

        HardwareApplyResult hardwareResult = await ApplyHardwareStateAsync(
            driver,
            profile.SidetoneEnabled,
            profile.SidetoneLevelPercent,
            profile.AutoPowerOffMinutes,
            profile.VoicePromptsEnabled,
            profile.HardwareEqEnabled,
            hardwareEqProfile,
            cancellationToken).ConfigureAwait(false);

        return new ProfileApplyResult(
            DspSucceeded: dspSucceeded,
            DspError: dspError,
            SpatialResult: spatialResult,
            HardwareSucceeded: hardwareResult.Succeeded,
            HardwareError: hardwareResult.ErrorMessage,
            IsApoMissing: isApoMissing,
            RequiredApoFeatureName: requiredApoFeature);
    }

    public async Task<DspApplyResult> ApplyPlaybackDspAsync(
        EqProfile eqProfile,
        SpatialMode spatialMode,
        string? heSuViWavPath,
        bool eqBypassed,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(eqProfile);

        if (!IsEqualizerApoInstalled())
        {
            bool softwareEqNeeded = !eqBypassed && ApoRequirementPolicy.HasNonFlatEq(eqProfile);
            bool heSuViNeeded = ApoRequirementPolicy.IsHeSuViRequired(spatialMode);
            if (!softwareEqNeeded && !heSuViNeeded)
            {
                return new DspApplyResult(Succeeded: true);
            }

            string featureName = softwareEqNeeded && heSuViNeeded
                ? "Software EQ and HeSuVi spatial audio"
                : heSuViNeeded
                    ? "HeSuVi spatial audio"
                    : "Software EQ";

            return new DspApplyResult(
                Succeeded: false,
                ErrorMessage: $"{GetAudioEngineName()} is required for {featureName}.",
                IsApoMissing: true,
                RequiredFeatureName: featureName);
        }

        EqProfile effectiveEq = eqBypassed
            ? EqProfile.CreateFlat(eqProfile.Name)
            : eqProfile;

        try
        {
            await _dspConfigWriter
                .ApplyPlaybackAsync(effectiveEq, spatialMode, heSuViWavPath, cancellationToken)
                .ConfigureAwait(false);
            return new DspApplyResult(Succeeded: true);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return new DspApplyResult(Succeeded: false, ErrorMessage: ex.Message);
        }
    }

    public async Task<DspApplyResult> ApplyMicDspAsync(
        MicDspSettings micSettings,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(micSettings);

        if (!IsEqualizerApoInstalled())
        {
            if (!ApoRequirementPolicy.IsMicDspRequired(micSettings))
            {
                return new DspApplyResult(Succeeded: true);
            }

            return new DspApplyResult(
                Succeeded: false,
                ErrorMessage: $"{GetAudioEngineName()} is required for Microphone DSP.",
                IsApoMissing: true,
                RequiredFeatureName: "Microphone DSP");
        }

        try
        {
            await _dspConfigWriter.ApplyMicDspAsync(micSettings, cancellationToken).ConfigureAwait(false);
            return new DspApplyResult(Succeeded: true);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return new DspApplyResult(Succeeded: false, ErrorMessage: ex.Message);
        }
    }

    public Task<SpatialSwitchResult> ApplySpatialModeAsync(
        SpatialMode mode,
        CancellationToken cancellationToken = default) =>
        _spatialAudioService.SetModeAsync(mode, cancellationToken);

    public async Task<HardwareApplyResult> ApplyHardwareStateAsync(
        IHeadsetDriver? driver,
        bool? sidetoneEnabled,
        int? sidetoneUiPercent,
        int? autoPowerOffMinutes = null,
        bool? voicePromptsEnabled = null,
        bool? hardwareEqEnabled = null,
        EqProfile? hardwareEqProfile = null,
        CancellationToken cancellationToken = default)
    {
        if (driver is null || driver.ConnectionState != HeadsetConnectionState.Connected)
        {
            return new HardwareApplyResult(Succeeded: true);
        }

        try
        {
            HeadsetCapabilities caps = driver.Capabilities;
            bool canToggle = caps.HasFlag(HeadsetCapabilities.SidetoneToggle);
            bool canLevel = caps.HasFlag(HeadsetCapabilities.SidetoneLevel);

            if ((canToggle || canLevel) && driver is ISidetoneControl sidetone)
            {
                if (canToggle && sidetoneEnabled == true)
                {
                    await sidetone.SetSidetoneEnabledAsync(true, cancellationToken).ConfigureAwait(false);
                    if (canLevel && sidetoneUiPercent.HasValue)
                    {
                        int driverPercent = SidetoneCurveMapper.UiPercentToDriverPercent(
                            sidetoneUiPercent.Value,
                            sidetone.SidetoneGainRange);
                        await sidetone.SetSidetoneLevelAsync(driverPercent, cancellationToken).ConfigureAwait(false);
                    }
                }
                else
                {
                    if (canLevel && sidetoneUiPercent.HasValue)
                    {
                        int driverPercent = SidetoneCurveMapper.UiPercentToDriverPercent(
                            sidetoneUiPercent.Value,
                            sidetone.SidetoneGainRange);
                        await sidetone.SetSidetoneLevelAsync(driverPercent, cancellationToken).ConfigureAwait(false);
                    }

                    if (canToggle && sidetoneEnabled.HasValue)
                    {
                        await sidetone.SetSidetoneEnabledAsync(sidetoneEnabled.Value, cancellationToken).ConfigureAwait(false);
                    }
                }
            }

            if (caps.HasFlag(HeadsetCapabilities.AutoPowerOff) &&
                driver is IAutoPowerOffControl autoPowerOff &&
                autoPowerOffMinutes.HasValue)
            {
                await autoPowerOff.SetAutoPowerOffMinutesAsync(autoPowerOffMinutes.Value, cancellationToken).ConfigureAwait(false);
            }

            if (caps.HasFlag(HeadsetCapabilities.VoicePrompts) &&
                driver is IVoicePromptControl voicePrompts &&
                voicePromptsEnabled.HasValue)
            {
                await voicePrompts.SetVoicePromptsEnabledAsync(voicePromptsEnabled.Value, cancellationToken).ConfigureAwait(false);
            }

            if (caps.HasFlag(HeadsetCapabilities.HardwareEq) &&
                driver is IHardwareEqControl hardwareEq)
            {
                if (hardwareEqEnabled.HasValue)
                {
                    await hardwareEq.SetHardwareEqEnabledAsync(hardwareEqEnabled.Value, cancellationToken).ConfigureAwait(false);
                }

                if (hardwareEqEnabled == true && hardwareEqProfile is not null)
                {
                    await hardwareEq.ApplyHardwareEqAsync(hardwareEqProfile, cancellationToken).ConfigureAwait(false);
                }
            }

            return new HardwareApplyResult(Succeeded: true);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            return new HardwareApplyResult(Succeeded: false, ErrorMessage: ex.Message);
        }
    }
}
