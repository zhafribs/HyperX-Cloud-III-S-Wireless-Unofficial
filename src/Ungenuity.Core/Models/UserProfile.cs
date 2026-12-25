namespace Ungenuity.Core.Models;

public sealed record UserProfile(
    string Id,
    string Name,
    EqProfile EqProfile,
    MicDspSettings MicDspSettings,
    SpatialMode SpatialMode,
    string? HeSuViWavPath = null,
    bool? SidetoneEnabled = null,
    int? SidetoneLevelPercent = null,
    int? AutoPowerOffMinutes = null,
    bool? VoicePromptsEnabled = null,
    bool? HardwareEqEnabled = null,
    bool EqBypassed = false)
{
    public static IReadOnlyList<UserProfile> CreateDefaultProfiles()
    {
        bool useLinuxDefaults = OperatingSystem.IsLinux();
        const string defaultHeSuViPath = "~/.local/share/hyperx-cloud3s/hrir/dtshx.wav";

        return
        [
            new UserProfile(
                Id: "flat",
                Name: "Flat",
                EqProfile: EqProfile.CreateFlat("Flat"),
                MicDspSettings: MicDspSettings.Default,
                SpatialMode: useLinuxDefaults ? SpatialMode.HeSuVi : SpatialMode.Off,
                HeSuViWavPath: useLinuxDefaults ? defaultHeSuViPath : null,
                SidetoneEnabled: false,
                SidetoneLevelPercent: 50,
                AutoPowerOffMinutes: useLinuxDefaults ? 0 : null,
                VoicePromptsEnabled: useLinuxDefaults ? true : null,
                HardwareEqEnabled: useLinuxDefaults ? true : null),

            new UserProfile(
                Id: "competitive-fps",
                Name: "Competitive FPS",
                EqProfile: CreateEqProfile(
                    "Competitive FPS",
                    preampDb: 0.0,
                    gainsDb: [-3.0, -2.5, -1.5, 0.0, 0.5, 1.5, 3.0, 4.0, 3.5, 2.0]),
                MicDspSettings: useLinuxDefaults
                    ? new MicDspSettings(
                        RnNoiseEnabled: true,
                        RnnoiseChunkData: null,
                        HighPassEnabled: true,
                        HighPassHz: MicDspSettings.DefaultHighPassHz,
                        LowGainDb: 0.0,
                        MidGainDb: 0.0,
                        HighGainDb: 0.0,
                        GainDb: 0.0)
                    : new MicDspSettings(
                        RnNoiseEnabled: true,
                        RnnoiseChunkData: null,
                        HighPassEnabled: true,
                        HighPassHz: MicDspSettings.DefaultHighPassHz,
                        LowGainDb: -1.5,
                        MidGainDb: 2.0,
                        HighGainDb: 1.5,
                        GainDb: 0.0),
                SpatialMode: useLinuxDefaults ? SpatialMode.HeSuVi : SpatialMode.DtsHeadphoneX,
                HeSuViWavPath: useLinuxDefaults ? defaultHeSuViPath : null,
                SidetoneEnabled: !useLinuxDefaults,
                SidetoneLevelPercent: useLinuxDefaults ? 50 : 60,
                AutoPowerOffMinutes: useLinuxDefaults ? 0 : null,
                VoicePromptsEnabled: useLinuxDefaults ? true : null,
                HardwareEqEnabled: useLinuxDefaults ? true : null),

            new UserProfile(
                Id: "music",
                Name: "Music",
                EqProfile: CreateEqProfile(
                    "Music",
                    preampDb: 0.0,
                    gainsDb: [2.5, 3.0, 1.5, 0.0, -0.5, 0.0, 1.0, 2.0, 2.5, 2.0]),
                MicDspSettings: MicDspSettings.Default,
                SpatialMode: SpatialMode.Off,
                HeSuViWavPath: null,
                SidetoneEnabled: false,
                SidetoneLevelPercent: 50),

            new UserProfile(
                Id: "voice-calls",
                Name: "Voice / Calls",
                EqProfile: CreateEqProfile(
                    "Voice / Calls",
                    preampDb: 0.0,
                    gainsDb: [-4.0, -3.0, -1.0, 0.5, 2.0, 3.0, 2.5, 1.0, -1.0, -2.0]),
                MicDspSettings: new MicDspSettings(
                    RnNoiseEnabled: true,
                    RnnoiseChunkData: null,
                    HighPassEnabled: true,
                    HighPassHz: MicDspSettings.DefaultHighPassHz,
                    LowGainDb: -2.0,
                    MidGainDb: 2.5,
                    HighGainDb: 1.5,
                    GainDb: 2.0),
                SpatialMode: SpatialMode.Off,
                HeSuViWavPath: null,
                SidetoneEnabled: true,
                SidetoneLevelPercent: 65),
        ];
    }

    private static EqProfile CreateEqProfile(string name, double preampDb, IReadOnlyList<double> gainsDb)
    {
        var freqs = EqProfile.DefaultBandFrequenciesHz;
        var bands = new EqBand[freqs.Count];
        for (int i = 0; i < freqs.Count; i++)
        {
            bands[i] = new EqBand(freqs[i], gainsDb[i]);
        }

        return new EqProfile(name, preampDb, bands);
    }
}
