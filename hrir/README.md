# HeSuVi HRIR assets

`dtshx.wav` is a 14-channel, 48 kHz HeSuVi head-related impulse response extracted from the
official HeSuVi 2.0.0.1 release (https://sourceforge.net/projects/hesuvi/). It is the file used by
the default Linux profiles (`~/.local/share/hyperx-cloud3s/hrir/dtshx.wav`); the Nix package installs
it under `share/hyperx-cloud3s/hrir/` and the app falls back to that copy when the local file is not
present.

HeSuVi and its impulse responses are third-party works by their respective authors; this copy is
kept here only as a personal backup for the default configuration. Check HeSuVi's license before
redistributing these assets elsewhere. This project is not affiliated with HyperX, HP or HeSuVi.
