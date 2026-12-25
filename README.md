# HyperX Cloud III S Wireless - Unofficial

A native Linux desktop control panel, system-tray app and PipeWire audio backend for the
**HyperX Cloud III S Wireless** headset (2.4 GHz dongle: `03f0:06be` / `03f0:02cc`).

> Unofficial community project. Not affiliated with, endorsed by, or sponsored by HP Inc. or HyperX.
> "HyperX", "Cloud III S" and "NGENUITY" are trademarks of their respective owners.

This project is a fork of [Ungenuity](https://github.com/omarafifi-1/Ungenuity) (GPL-3.0) focused on
making the Cloud III S Wireless control experience work natively on Linux. The HID protocol
documentation in [docs/PROTOCOL.md](docs/PROTOCOL.md) comes from
[cloud3s-web-control](https://github.com/Tomlacko/cloud3s-web-control) (Unlicense).

## What works on Linux

### On the headset over USB HID (2.4 GHz dongle)

- Battery percentage, charging state, dongle/headset link and standby detection
- Sidetone (mic monitoring) on/off and level (`-6` to `+6 dB`, firmware-dependent)
- Auto power-off timer (`Never`, 10/20/30 min)
- Voice prompts on/off
- Hardware microphone mute status (headset button)
- 10-band on-device EQ (`±8 dB`) with profiles, saved in the headset

### PC audio side via PipeWire

- Playback and microphone volume, mute and default endpoint discovery through `pactl`
- 10-band software playback EQ via PipeWire filter chains, with automatic negative preamp headroom
- Microphone DSP: RNNoise noise suppression, high-pass rumble filter, 3-band voice EQ and mic gain
- Live microphone peak metering via PipeWire capture (`parec`) while the Microphone tab is open
- Profiles (`Flat`, `Competitive FPS`, `Music`, `Voice / Calls` + custom) applied on startup and
  headset reconnect
- Linux default profiles: `Flat` and `Competitive FPS` use HeSuVi with
  `~/.local/share/hyperx-cloud3s/hrir/dtshx.wav`, auto power-off Never, voice prompts on and
  hardware EQ on, with `Competitive FPS` active by default. A bundled 14-channel `dtshx.wav`
  (`hrir/dtshx.wav`) is installed by the Nix package and used automatically when the local file is
  missing; otherwise the speaker path falls back to normal stereo/EQ instead of failing. You can
  still pick another 14-channel HeSuVi `hrir.wav` in Spatial Audio.
- Switches the default sink/source to the DSP virtual devices while PC-side effects are active and
  restores them when disabled or when the app exits cleanly
- System tray icon that appears **only while the headset is connected**; closing the window keeps
  the app in the background
- Single-instance window focus, launch on startup (with start-minimized option), diagnostics and
  optional HID packet tracing (`--hid-trace`)
- Linux compositor/CLI control actions while the app is running:
  `hyprx-cloud3s --toggle-mic-mute`, `--toggle-sidetone`, `--toggle-eq-bypass`, `--toggle-rnnoise`,
  `--quit`

## Current limitations

- **Spatial audio:** **HeSuVi** works on Linux through PipeWire convolution. The Nix package bundles
  a 14-channel `hrir/dtshx.wav` used by default; you can still choose another HeSuVi `hrir.wav` in
  the Spatial Audio tab. DTS Headphone:X and Windows Sonic remain Windows-only; selecting them on
  Linux shows a warning.
- **Bundled HRIR:** `hrir/dtshx.wav` comes from the official HeSuVi 2.0.0.1 release and is included
  as a backup for the default profile; check HeSuVi's asset terms before redistributing it.
- **Global custom keybinds are Windows-only.** On Linux, bind your compositor shortcuts to the CLI
  actions instead (sent to the running app): `hyprx-cloud3s --toggle-mic-mute`, `--toggle-sidetone`,
  `--toggle-eq-bypass`, `--toggle-rnnoise`, plus `--quit`. The Windows Raw Input shortcut backend is
  retained for Windows builds; on Linux the shortcut service is inactive.
- **No firmware updates.** Firmware flashing is deliberately not implemented — a failed update can
  brick the headset. Use a Windows machine with NGENUITY if a firmware update is required.
- **No Bluetooth control channel.** Keep the headset in 2.4 GHz dongle mode for HID controls and
  PC-side DSP. The USB-C cable is for charging/firmware only.
- In-app self-updating is disabled on Linux; update through your package manager.

## Install on NixOS

The repository is a flake with a NixOS module. Example:

```nix
{
  inputs = {
    nixpkgs.url = "github:NixOS/nixpkgs/nixos-unstable";
    hyperx-cloud3s = {
      url = "github:zhafribs/HyperX-Cloud-III-S-Wireless-Unofficial";
      inputs.nixpkgs.follows = "nixpkgs";
    };
  };

  outputs = { self, nixpkgs, hyperx-cloud3s, ... }: {
    nixosConfigurations.my-host = nixpkgs.lib.nixosSystem {
      system = "x86_64-linux";
      modules = [
        hyperx-cloud3s.nixosModules.default
        {
          hardware.hyperx-cloud3s-unofficial.enable = true;
        }
      ];
    };
  };
}
```

The module installs the package, desktop entry and udev rules, and by default adds the kernel quirk
`usbcore.quirks=03f0:06be:r,03f0:02cc:r` (a reboot or writing the quirk to sysfs and replugging the
dongle is needed for it to take effect). Enable it only on hosts where the Cloud III S dongle is
present; NixOS evaluates the flake before USB hotplug, so device gating is per host/hardware config.
Options:

- `hardware.hyperx-cloud3s-unofficial.enable`
- `hardware.hyperx-cloud3s-unofficial.kernelQuirk` (default `true`)
- `hardware.hyperx-cloud3s-unofficial.installUdevRules` (default `true`)
- `hardware.hyperx-cloud3s-unofficial.package`

After installing, launch **HyperX Cloud III S Wireless - Unofficial** from your application launcher,
or run `Ungenuity` / `hyprx-cloud3s` from a terminal.

### Manual / non-NixOS setup

- Install PipeWire, WirePlumber, `pactl` (pulseaudio tools) and `pipewire` in `PATH`.
- Optional but recommended for RNNoise: install `rnnoise-plugin` and point
  `HYPRX_RNNOISE_PLUGIN` at `librnnoise_ladspa.so`.
- Copy `linux/70-hyperx-cloud3s.rules` to `/etc/udev/rules.d/` and reload udev:
  `sudo udevadm control --reload-rules && sudo udevadm trigger`.
- If HID reads time out while the headset link answers (a known kernel enumeration issue with this
  dongle), add `usbcore.quirks=03f0:06be:r,03f0:02cc:r` to the kernel command line and replug the
  dongle.
- Build from source: `dotnet build src/Ungenuity.App.Avalonia/Ungenuity.App.Avalonia.csproj -c Release`
  then run `dotnet src/Ungenuity.App.Avalonia/bin/Release/net10.0/Ungenuity.dll`.

## Development

```bash
nix develop
dotnet build src/Ungenuity.App.Avalonia/Ungenuity.App.Avalonia.csproj -c Release
dotnet test tests/Ungenuity.Linux.Tests/Ungenuity.Linux.Tests.csproj -c Release
nix build .#default
```

Linux-specific code lives in `src/Ungenuity.Audio.Linux`:

- `LinuxAudioEndpointService` — PipeWire endpoints, volume, mute and change notifications via `pactl`
- `LinuxPipeWireConfigBuilder` — generates standalone PipeWire filter-chain configs for playback EQ
  and microphone DSP
- `LinuxPipeWireDspConfigWriter` — owns the `pipewire -c <config>` helper processes, switches the
  default sink/source to virtual nodes and restores them on exit
- `LinuxSpatialAudioService` — tracks Off/HeSuVi mode and rejects Windows-only DTS/Sonic modes
- `LinuxAudioPrerequisitesChecker` — diagnostics for PipeWire and RNNoise plugin availability

The Linux test project uses no headset or audio server: config generation and `pactl` JSON parsing are
covered by unit tests (`tests/Ungenuity.Linux.Tests`). The upstream Windows test project
(`tests/Ungenuity.Tests`) remains in the repository and targets `net10.0-windows`.

## Credits and license

Based on [Ungenuity](https://github.com/omarafifi-1/Ungenuity) by omarafifi-1 (GPL-3.0). Protocol
research and credits: [cloud3s-web-control](https://github.com/Tomlacko/cloud3s-web-control) (Unlicense),
[HyperHeadset](https://github.com/LennardKittner/HyperHeadset) (MIT),
[HeadsetControl #486](https://github.com/Sapd/HeadsetControl/issues/486) and
[HaloBattery](https://github.com/HeyOkay/HaloBattery) (MIT).

This project is licensed under the GNU General Public License v3.0 — see [LICENCE](LICENCE).
