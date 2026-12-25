# Changelog

All notable changes to **Ungenuity** are documented in this file.

## [Linux fork 2.4.0-linux.1] - 2026-12-25

Forked as **HyperX Cloud III S Wireless - Unofficial** from Ungenuity v2.4.0.

### Added
- **Linux PipeWire audio backend (`Ungenuity.Audio.Linux`):** endpoint discovery, playback/microphone volume and mute through `pactl`, change notifications, and graceful restore of default sink/source.
- **PipeWire filter-chain DSP:** 10-band software playback EQ with automatic preamp headroom, plus microphone RNNoise suppression, high-pass filter, 3-band voice EQ and mic gain. Helper processes are cleaned up on graceful exit and orphaned processes are reaped on next launch.
- **Linux diagnostics:** PipeWire + RNNoise LADSPA availability checks, Linux-specific Settings checklist, and engine-neutral error messages.
- **Linux tray behavior:** the tray icon is hidden until a headset connects and appears while connected.
- **Nix flake, package and NixOS module:** `nix build`, `nix develop`, desktop entry, udev rules, optional `usbcore.quirks=03f0:06be:r,03f0:02cc:r` kernel quirk, `rnnoise-plugin` wiring and wrapper environment.
- **HeSuVi 7.1 HRTF convolution on Linux:** `LinuxPipeWireConfigBuilder` generates an 8-channel 7.1 virtual sink with PipeWire `convolver` nodes fed by a 14-channel HeSuVi `hrir.wav`, mixing to stereo with the playback EQ applied afterwards; DTS Headphone:X and Windows Sonic remain Windows-only.
- **Graceful SIGTERM/SIGINT handling** so stopping the app restores PipeWire defaults and stops filter chains.
- **CLI actions over the single-instance socket:** `--toggle-mic-mute`, `--toggle-sidetone`, `--toggle-eq-bypass`, `--toggle-rnnoise` and `--quit` work while the app is running, so compositors can bind them as Linux global shortcuts.
- **Live microphone peak metering on Linux** using `parec` with the same perceptual meter curve as the Windows backend.
- **Linux default profiles updated:** `Flat` and `Competitive FPS` use HeSuVi with the portable path `~/.local/share/hyperx-cloud3s/hrir/dtshx.wav`, auto power-off Never (`0`), voice prompts on and hardware EQ on; `Competitive FPS` uses neutral mic EQ and is seeded as the active profile. A bundled 14-channel `hrir/dtshx.wav` is installed by the Nix package and used automatically when the local file is missing; otherwise the path falls back to normal stereo/EQ.
- **Linux test project** (`tests/Ungenuity.Linux.Tests`) covering PipeWire config generation, `pactl` JSON parsing, mic meter curve, Unix IPC commands, HeSuVi graph generation and the Linux default profile seed.

### Changed
- Branding/repo presentation focused on the HyperX Cloud III S Wireless - Unofficial fork while retaining upstream drivers and Windows code paths.
- `AudioDiagnosticStatus` now carries `EngineDisplayName`, letting the UI show PipeWire on Linux and Equalizer APO on Windows.
- Linux hardware playback and capture run through the PipeWire backend while the upstream Windows Equalizer APO/NAudio path is unchanged.

### Known limitations
- DTS Headphone:X and Windows Sonic are Windows-only; HeSuVi works on Linux with a user-supplied 14-channel HeSuVi `hrir.wav`.
- Global custom keybinds and in-app updates remain Windows-only; on Linux bind compositor shortcuts to the CLI action flags and update through NixOS.
- Firmware flashing is intentionally not implemented.

## [2.4.0] - 2026-12-24

### Added
- **HyperX Cloud II Wireless (Kingston `0x0951:0x1718`) Support:** Added `Cloud2WirelessKingstonDriver` and `Cloud2WirelessKingstonProtocol` supporting live battery percentage and voltage with transient `0%` (`>= 3500 mV`) boot debounce, charging state (`BB 03`), firmware version (`BB 11` via `IHeadsetDriver.FirmwareVersion`), Standby/Pairing/Wake reconnect (`BB 01`: `0x01`/`0x04` connected, `0x02` pairing, `0x03` standby), interactive binary Sidetone ON/OFF (`BB 19`), Auto Power-Off (`BB 1A` GET / `BB 18` SET with `BB 1A` verification), non-mutating DSP status query (`0x0A`), live read-only Hardware Mic Mute (`IHardwareMicMuteMonitor`) and 7.1 Surround (`IHardwareSurroundMonitor`) status indicators, plus full Equalizer APO EQ, RNNoise mic DSP, Spatial Audio, and global keybinds via `HeadsetAudioTarget.Cloud2WirelessKingston`.
- **Windows Overlapped Single-Handle HID Transport:** Added `Win32OverlappedHidInterop`, `PlatformKingstonHidTransport`, and `KingstonHidSession` using a single overlapped `CreateFileW` handle (`HidD_SetNumInputBuffers(64)`), single-thread serialized I/O loop with mandatory `HidD_GetInputReport(0x06)` pre-reads, ~100 ms write pacing, non-fatal Win32 Error `31` (`ERROR_GEN_FAILURE`) handling, and automatic `HidSharp` fallback on non-Windows platforms.
- **Hardware 7.1 Surround Read-Only UI Indicators:** Added capability-gated (`HeadsetCapabilities.HardwareSurroundStatus`) live read-only Hardware 7.1 Surround status pills on **Dashboard** and **Spatial Audio**.

## [2.3.0] - 2026-12-22

### Added
- **Custom Keybinds / Global Shortcuts (Windows):** Added a dedicated **Custom Keybinds** tab backed by a Win32 Raw Input message-only window (`WindowsRawInputShortcutService` + `RawInputShortcutStateMachine`) with on-demand keyboard and mouse registration for six global actions: Mic Mute (`TOGGLE`), Push-to-Mute Mic (`HOLD`), Sidetone (`TOGGLE`), Playback EQ Bypass (`TOGGLE`), Mic RNNoise (`TOGGLE`), and Spatial Audio (`TOGGLE`).
- **Master Toggle & System Tray Control:** Added a master **Enable Custom Keybinds** toggle and a synced checkable **Custom Keybinds** system tray menu item so all shortcuts can be paused while typing without clearing saved bindings.
- **Universal Input Capture & Validation:** Supports live recording of a single key or up to 2 modifiers + 1 key (e.g., `Ctrl + Alt + D`) plus `Middle Click`, `Mouse4`, and `Mouse5`, with duplicate-binding conflict detection, bare typing-key hints, `Esc`/Cancel restoration, automatic capture cancellation on tab switch or hide/minimize, and a non-destructive capability note when the active headset lacks sidetone toggle.
- **Core Audio Mic Mute & Push-to-Mute:** Added `GetCaptureMuteAsync` / `SetCaptureMuteAsync` mute control with serialized dispatch, key-repeat suppression, and failsafe release on hold end, master disable, binding removal, or shutdown so the mic is restored to its prior state.
- **Optional Synthesized Audio Cues:** Added `WindowsShortcutAudioCueService` using NAudio to synthesize soft, fade-enveloped in-memory PCM confirmation tones (`Activated` rising pair, `Deactivated` falling pair) with zero external audio files, gated by a persisted **Audio Cues** toggle and isolated from shortcut execution on audio errors.

## [2.2.0] - 2026-12-21

### Added
- **HyperX Cloud Alpha Wireless Support (`0x03F0:0x098D`):** Added full USB HID wireless support for Cloud Alpha Wireless, including live battery percentage and USB-C charging state, dongle Standby/Connected detection, toggle-only sidetone with wake restore, 10 / 20 / 30 min auto power-off timer, voice prompts toggle, physical mic-mute status badge, boom-mic attach/detach detection, and software EQ / Spatial Audio via Equalizer APO.

### Fixed
- **HID Trace Logging Fixes:** Injected `IHidTraceLogger` into `Cloud3WiredDriver` across `HeadsetDriverRegistry`, `AvaloniaCompositionRoot`, and legacy WPF `App.xaml.cs` to log `SetFeature` TX, `GetFeature` RX, and connect/disconnect events. Toggling **HID packet trace logging** on now immediately writes a session marker line so `%AppData%\Ungenuity\hid-trace.log` is created right away.
- **Hot-Plug Driver Re-Discovery on Reconnect:** Updated `MainViewModel.ReconnectHeadsetAsync()` to re-run driver discovery before reconnecting. When a different or newly plugged-in headset/wireless receiver is detected after startup, Ungenuity cleanly detaches/disposes the previous driver, swaps `_activeDriver`, rebinds events/capabilities/audio target, and connects the newly discovered driver.

## [2.1.0] - 2026-12-19

### Added
- **Optional Equalizer APO Support:** Added centralized `ApoRequirementPolicy` detection so users on onboard Hardware EQ headsets (such as HyperX Cloud III S Wireless) or non-APO profiles no longer see alarming missing-APO errors. Equalizer APO config writes and error notifications are silently suppressed when APO is absent and unused, `Settings & Setup` displays a neutral `Not Installed (Optional)` status (with an optional install link), and a single non-spammy inline notice appears only when an APO-dependent feature (Software EQ, RNNoise/Mic DSP, or HeSuVi) is actively enabled.
- **Silent / Minimized Auto-Startup (`--minimized`):** Added a persisted `Start minimized to system tray` setting (enabled by default) directly beneath `Launch on Startup`, updating both Windows (`HKCU\Software\Microsoft\Windows\CurrentVersion\Run`) and Linux (`.desktop` autostart) entries to append `--minimized` when active. Launching with `--minimized` runs headlessly in the system tray (`ShutdownMode.OnExplicitShutdown`) with lazy `MainWindow` creation and zero login window or taskbar flash.
- **In-App GitHub Releases Update Checker & Safe Updater:** Added `IUpdateService` / `GitHubUpdateService` to check `releases/latest` automatically (~10s after startup, toggleable) or manually from `Settings & Setup`, with persisted `SkippedUpdateVersion` support. Installed Windows builds download the setup `.exe` and `SHA256SUMS.txt` into `%TEMP%\UngenuityUpdate\`, show a high-contrast progress bar with live MB/percent/phase labels (`Downloading`, `Verifying SHA-256 checksum...`, `Verified. Launching installer...`), verify the SHA-256 hash before launching with `/SILENT /CLOSEAPPLICATIONS /FORCECLOSEAPPLICATIONS /NORESTART`, and exit cleanly for seamless in-place upgrades (`CloseApplications=force` + `PrepareToInstall` grace-period handling in `Ungenuity.iss`). Portable and Linux builds fall back to opening the release URL in the default browser.

### Fixed
- **HyperX Cloud III S Wireless "Power State" Recovery:** Fixed Dashboard `Power State` remaining stuck on `Reading...` after switching from Bluetooth back to 2.4 GHz Adapter mode while the dongle remained plugged in. Added missing `PowerStateDisplay` `PropertyChanged` notifications in `DeviceDiagnosticsViewModel`, separated battery percent and charging telemetry reads on reconnect, and updated both `Cloud3SWirelessDriver` and `Cloud3WirelessDriver` with nullable charging state tracking and debounced (`400 ms`) in-band wake re-queries.

## [2.0.0] - 2026-12-17

### Added
- **Avalonia 12 Studio Dark Bento UI:** Complete cross-platform desktop UI redesign built on Avalonia 12 and shared `Ungenuity.Presentation` MVVM ViewModels (`src/Ungenuity.App` WPF-UI client retained as a Windows fallback).
- **Scoped Live Microphone Metering:** Added live WASAPI microphone peak metering (`AudioSampleLevelCalculator` + `MicLevelMeterControl`) that activates only while the Microphone tab is open to eliminate idle audio capture overhead.
- **Dynamic Wireless Battery Glyph:** Added proportional `BatteryIconControl` with live fill level and charging indicator in the top status bar for wireless HyperX Cloud III models.
- **Windows Installer & Automated Release Packager:**
  - Added native dark-mode Inno Setup installer (`installer/Ungenuity.iss`) with on-demand downloads for Equalizer APO `1.4.2` (SHA-256 verified), NirSoft SoundVolumeView (`x64`), and RNNoise VST2 `v1.22` (SHA-256 verified).
  - Added automated test-gated release script (`scripts/build-release.ps1`) producing single-file self-contained `Ungenuity.exe`, `Ungenuity-Setup-v2.0.0-win-x64.exe`, `Ungenuity-v2.0.0-win-x64-portable.zip`, and `SHA256SUMS.txt`.
- **Zero-Config Tool Auto-Detection:** `SpatialAudioService` now automatically resolves installer-placed `Tools\SoundVolumeView\SoundVolumeView.exe` alongside Equalizer APO and RNNoise VST2 plugins.
- **Cross-Platform Shell & Single-Instance Guard:** Added cross-platform single-instance focus restoration (Windows `Mutex` + `EventWaitHandle`; Linux lock file + Unix domain socket IPC), `PerMonitorV2` DPI awareness, and a monochrome 3-bar system tray icon.
- **Linux `x64` Source Build Support:** Added `net10.0` Linux `x64` compilation support with native Avalonia UI and HidSharp USB HID drivers paired with safe no-op host audio/DSP fallbacks ahead of Linux DSP packaging in `v2.x`.

### Changed
- **Single-File Distribution (`Ungenuity.exe`):** Windows releases now publish as a single-file self-contained `Ungenuity.exe` (`PublishSingleFile` + `IncludeNativeLibrariesForSelfExtract`) with zero loose runtime DLL clutter.
- **Seamless `v1.1.1` → `v2.0.0` Upgrade Compatibility:** Preserves existing `%AppData%\Ungenuity\` user profiles (safely defaulting newer fields such as `EqBypassed`), cleanly closes running tray instances via the single-instance mutex during setup, and removes/replaces legacy `CloudControl` / WPF Windows startup registry entries.

## [1.1.1] - 2026-12-16

### Added
- Enabled wireless sidetone gain control (`0–5` discrete hardware steps on Cloud III Wireless; `-6` to `+6 dB` on Cloud III S Wireless).
- Added safe read-only and guarded sidetone probing support to `Ungenuity.Probe`.

### Fixed
- Persisted **EQ Bypass** state reliably across application restarts and profile switches.

## [1.1.0] - 2026-12-13

### Added
- Added USB HID support for **HyperX Cloud III Wireless** (`0x03F0:0x05B7`, `0x03F0:0x0C9D`) and **HyperX Cloud III S Wireless** (`0x03F0:0x06BE`, `0x03F0:0x02CC`), including live battery percentage, charging state, dongle Standby/Connected detection, auto power-off timer, voice prompts toggle (3 S), hardware mic-mute badge, and 10-band On-Device Hardware EQ (`±8 dB` on 3 S).
- Added shared Feature + Interrupt HID transport (`HidInterruptSession`) and driver-scoped `HeadsetAudioTarget` endpoint matching using immutable Core Audio `PKEY_DeviceInterface_FriendlyName` and dynamic `{ENDPOINT_GUID}` Equalizer APO scoping.
- Added opt-in HID packet trace logging (`--hid-trace`) and read-only `Ungenuity.Probe --dump` diagnostics.

## [1.0.0] - 2026-12-11

### Added
- Initial public Windows release supporting **HyperX Cloud III Wired** (`0x03F0:0x089D`) USB HID sidetone toggle and gain control.
- Fluent WPF-UI desktop dashboard with 10-band Equalizer APO playback EQ, RNNoise VST2 AI noise suppression, High-Pass filter, 3-band voice tone EQ, Windows Spatial Audio / HeSuVi switching, and atomic JSON profile persistence.
