namespace Ungenuity.Core.Models;

public sealed record AudioDiagnosticStatus(
    bool IsEqualizerApoInstalled,
    string? EqualizerApoInstallPath,
    bool HasMasterConfigIncludes,
    bool IsRnNoisePluginInstalled,
    string? RnNoisePluginPath,
    bool IsSoundVolumeViewAvailable,
    string? SoundVolumeViewPath,
    IReadOnlyList<string> Warnings,
    string EngineDisplayName = "Equalizer APO");
