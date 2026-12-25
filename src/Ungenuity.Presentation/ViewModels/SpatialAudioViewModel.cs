using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ungenuity.Core.Models;
using Ungenuity.Presentation.Services;

namespace Ungenuity.Presentation.ViewModels;

public sealed partial class SpatialAudioViewModel : ObservableObject
{
    private readonly IFileDialogService _fileDialogService;
    private bool _suppressChangeNotification;

    public SpatialAudioViewModel(IFileDialogService fileDialogService)
    {
        _fileDialogService = fileDialogService ?? throw new ArgumentNullException(nameof(fileDialogService));
    }

    public Func<SpatialMode, string?, Task>? SpatialSettingsChanged { get; set; }

    [ObservableProperty]
    public partial SpatialMode SelectedMode { get; set; }

    [ObservableProperty]
    public partial string? HeSuViWavPath { get; set; }

    [ObservableProperty]
    public partial bool HasStatusMessage { get; set; }

    [ObservableProperty]
    public partial string StatusTitle { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string StatusMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsStatusError { get; set; }

    public bool IsOffSelected => SelectedMode == SpatialMode.Off;
    public bool IsDtsSelected => SelectedMode == SpatialMode.DtsHeadphoneX;
    public bool IsWindowsSonicSelected => SelectedMode == SpatialMode.WindowsSonic;
    public bool IsHeSuViSelected => SelectedMode == SpatialMode.HeSuVi;

    public string ActiveModeTitle => SelectedMode switch
    {
        SpatialMode.Off => "Stereo / Off",
        SpatialMode.DtsHeadphoneX => "DTS:X",
        SpatialMode.WindowsSonic => "Windows Sonic",
        SpatialMode.HeSuVi => "HeSuVi",
        _ => SelectedMode.ToString(),
    };

    public string ActiveEngineLabel => SelectedMode switch
    {
        SpatialMode.Off => "Direct Stereo",
        SpatialMode.DtsHeadphoneX => "Windows Spatial",
        SpatialMode.WindowsSonic => "Windows Spatial",
        SpatialMode.HeSuVi => "PC Convolution",
        _ => "System",
    };

    public string ActiveModeSummary => SelectedMode switch
    {
        SpatialMode.Off => "Direct stereo playback with zero spatial virtualization.",
        SpatialMode.DtsHeadphoneX => "Hardware-licensed DTS Headphone:X 3D surround positioning.",
        SpatialMode.WindowsSonic => "Built-in Windows Sonic spatial audio virtualization.",
        SpatialMode.HeSuVi => "Custom PC-side 7.1 HRTF impulse convolution.",
        _ => string.Empty,
    };

    public string ActiveModeExplanation => SelectedMode switch
    {
        SpatialMode.Off => "Plays native stereo audio straight to your headset without virtualization or HRTF processing. Best for music listening and neutral monitoring.",
        SpatialMode.DtsHeadphoneX => "Activates the hardware-licensed DTS Headphone:X spatial engine via Windows Spatial Sound for accurate 3D directional audio in games.",
        SpatialMode.WindowsSonic => "Enables Microsoft's built-in Windows Sonic spatializer for virtual 7.1 surround positioning without requiring an external license.",
        SpatialMode.HeSuVi => "Routes playback through a custom binaural .wav impulse response (Equalizer APO on Windows, PipeWire on Linux).",
        _ => string.Empty,
    };

    public bool HasHeSuViWavPath => !string.IsNullOrWhiteSpace(HeSuViWavPath);

    public string HeSuViWavFileName => HasHeSuViWavPath
        ? Path.GetFileName(HeSuViWavPath!.Trim())
        : "No .wav file selected";

    public string HeSuViWavPathDisplay => HasHeSuViWavPath
        ? HeSuViWavPath!.Trim()
        : "No impulse file selected — browse for a 7.1 HeSuVi .wav preset.";

    public bool ShowDashboardHeSuViFileRow => IsHeSuViSelected;

    public int SelectedModeIndex
    {
        get => SelectedMode switch
        {
            SpatialMode.Off => 0,
            SpatialMode.DtsHeadphoneX => 1,
            SpatialMode.WindowsSonic => 2,
            SpatialMode.HeSuVi => 3,
            _ => 0,
        };
        set
        {
            SpatialMode next = value switch
            {
                0 => SpatialMode.Off,
                1 => SpatialMode.DtsHeadphoneX,
                2 => SpatialMode.WindowsSonic,
                3 => SpatialMode.HeSuVi,
                _ => SpatialMode.Off,
            };

            if (SelectedMode != next)
            {
                SelectedMode = next;
                if (!_suppressChangeNotification && SpatialSettingsChanged is not null)
                {
                    _ = SpatialSettingsChanged(SelectedMode, NormalizedWavPath());
                }
            }
        }
    }

    public string ActiveModeDescription => SelectedMode switch
    {
        SpatialMode.Off => "Direct stereo playback with no spatial virtualization.",
        SpatialMode.DtsHeadphoneX => "Hardware-licensed DTS Headphone:X 3D surround positioning.",
        SpatialMode.WindowsSonic => "Built-in Windows Sonic spatial audio virtualization.",
        SpatialMode.HeSuVi => string.IsNullOrWhiteSpace(HeSuViWavPath)
            ? "Custom PC-side HRTF convolution (configure .wav in Spatial Audio)."
            : $"HeSuVi HRTF convolution active ({Path.GetFileName(HeSuViWavPath)}).",
        _ => string.Empty,
    };

    public void LoadFromProfile(SpatialMode mode, string? heSuViWavPath)
    {
        _suppressChangeNotification = true;
        try
        {
            SelectedMode = mode;
            HeSuViWavPath = string.IsNullOrWhiteSpace(heSuViWavPath) ? null : heSuViWavPath.Trim();
            NotifyModeFlags();
        }
        finally
        {
            _suppressChangeNotification = false;
        }
    }

    public void UpdateFromSwitchResult(SpatialSwitchResult? result)
    {
        if (result is null)
        {
            HasStatusMessage = false;
            StatusTitle = string.Empty;
            StatusMessage = string.Empty;
            IsStatusError = false;
            return;
        }

        if (!result.Succeeded)
        {
            HasStatusMessage = true;
            IsStatusError = true;
            StatusTitle = $"Spatial Audio Warning ({FormatModeName(result.RequestedMode)})";
            StatusMessage = result.ErrorMessage ?? "Unable to switch Windows Spatial Sound mode.";
            return;
        }

        HasStatusMessage = true;
        IsStatusError = false;
        StatusTitle = "Spatial Audio Active";
        StatusMessage = result.RequestedMode == SpatialMode.HeSuVi
            ? string.IsNullOrWhiteSpace(HeSuViWavPath)
                ? "Select a 14-channel HeSuVi hrir.wav to enable HRTF convolution."
                : $"HeSuVi HRTF convolution active: {HeSuViWavPath}"
            : $"Spatial mode switched to {FormatModeName(result.RequestedMode)}.";
    }

    [RelayCommand]
    private async Task SelectModeAsync(SpatialMode mode)
    {
        if (SelectedMode == mode)
        {
            return;
        }

        SelectedMode = mode;
        if (SpatialSettingsChanged is not null)
        {
            await SpatialSettingsChanged(SelectedMode, NormalizedWavPath()).ConfigureAwait(false);
        }
    }

    [RelayCommand]
    private async Task BrowseHeSuViWavAsync()
    {
        string? initialDir = !string.IsNullOrWhiteSpace(HeSuViWavPath)
            ? Path.GetDirectoryName(HeSuViWavPath)
            : null;

        string? selected = await _fileDialogService.PickWavFileAsync(initialDir).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(selected))
        {
            return;
        }

        _suppressChangeNotification = true;
        try
        {
            HeSuViWavPath = selected.Trim();
            SelectedMode = SpatialMode.HeSuVi;
            NotifyModeFlags();
        }
        finally
        {
            _suppressChangeNotification = false;
        }

        if (SpatialSettingsChanged is not null)
        {
            await SpatialSettingsChanged(SelectedMode, NormalizedWavPath()).ConfigureAwait(false);
        }
    }

    [RelayCommand]
    private async Task ClearHeSuViWavAsync()
    {
        if (string.IsNullOrWhiteSpace(HeSuViWavPath))
        {
            return;
        }

        HeSuViWavPath = null;
        if (SpatialSettingsChanged is not null && SelectedMode == SpatialMode.HeSuVi)
        {
            await SpatialSettingsChanged(SelectedMode, null).ConfigureAwait(false);
        }
    }

    partial void OnSelectedModeChanged(SpatialMode value)
    {
        NotifyModeFlags();
        if (!_suppressChangeNotification)
        {
            // Mode changes invoked via UI commands invoke SpatialSettingsChanged directly;
            // property-bound updates still keep radio/card indicators consistent.
        }
    }

    partial void OnHeSuViWavPathChanged(string? value)
    {
        OnPropertyChanged(nameof(ActiveModeDescription));
        OnPropertyChanged(nameof(HasHeSuViWavPath));
        OnPropertyChanged(nameof(HeSuViWavFileName));
        OnPropertyChanged(nameof(HeSuViWavPathDisplay));
        if (!_suppressChangeNotification && SelectedMode == SpatialMode.HeSuVi && SpatialSettingsChanged is not null)
        {
            _ = SpatialSettingsChanged(SelectedMode, NormalizedWavPath());
        }
    }

    private string? NormalizedWavPath() =>
        string.IsNullOrWhiteSpace(HeSuViWavPath) ? null : HeSuViWavPath.Trim();

    private void NotifyModeFlags()
    {
        OnPropertyChanged(nameof(IsOffSelected));
        OnPropertyChanged(nameof(IsDtsSelected));
        OnPropertyChanged(nameof(IsWindowsSonicSelected));
        OnPropertyChanged(nameof(IsHeSuViSelected));
        OnPropertyChanged(nameof(SelectedModeIndex));
        OnPropertyChanged(nameof(ActiveModeTitle));
        OnPropertyChanged(nameof(ActiveEngineLabel));
        OnPropertyChanged(nameof(ActiveModeSummary));
        OnPropertyChanged(nameof(ActiveModeExplanation));
        OnPropertyChanged(nameof(ActiveModeDescription));
        OnPropertyChanged(nameof(HasHeSuViWavPath));
        OnPropertyChanged(nameof(HeSuViWavFileName));
        OnPropertyChanged(nameof(HeSuViWavPathDisplay));
        OnPropertyChanged(nameof(ShowDashboardHeSuViFileRow));
    }

    private static string FormatModeName(SpatialMode mode) => mode switch
    {
        SpatialMode.Off => "Off",
        SpatialMode.DtsHeadphoneX => "DTS Headphone:X",
        SpatialMode.WindowsSonic => "Windows Sonic",
        SpatialMode.HeSuVi => "HeSuVi (Custom HRTF)",
        _ => mode.ToString(),
    };
}
