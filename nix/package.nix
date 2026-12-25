{
  lib,
  stdenv,
  buildDotnetModule,
  dotnetCorePackages,
  autoPatchelfHook,
  copyDesktopItems,
  makeDesktopItem,
  makeWrapper,
  fontconfig,
  freetype,
  icu,
  krb5,
  openssl,
  zlib,
  lttng-ust_2_12,
  libx11,
  libxcursor,
  libxext,
  libxi,
  libxrandr,
  libxfixes,
  libxrender,
  libice,
  libsm,
  libxkbcommon,
  libGL,
  alsa-lib,
  pipewire,
  pulseaudio,
  wireplumber,
  rnnoise-plugin,
  udev,
}: let
  runtimeLibs =
    [
      fontconfig
      freetype
      icu
      krb5
      openssl
      zlib
      lttng-ust_2_12
      libx11
      libxcursor
      libxext
      libxi
      libxrandr
      libxfixes
      libxrender
      libice
      libsm
      libxkbcommon
      libGL
      alsa-lib
      udev
    ]
    ++ lib.optionals stdenv.hostPlatform.isLinux [(lib.getLib stdenv.cc.cc)];

  rnnoisePlugin = "${rnnoise-plugin}/lib/ladspa/librnnoise_ladspa.so";
in
  buildDotnetModule (finalAttrs: {
    pname = "hyperx-cloud3s-unofficial";
    version = "2.4.0";

    src = lib.cleanSource ../.;

    projectFile = "src/Ungenuity.App.Avalonia/Ungenuity.App.Avalonia.csproj";
    nugetDeps = ./nuget-deps.json;

    dotnet-sdk = dotnetCorePackages.sdk_10_0;
    dotnet-runtime = dotnetCorePackages.runtime_10_0;

    dotnetInstallFlags = ["--framework" "net10.0"];

    executables = ["Ungenuity"];

    nativeBuildInputs = [
      autoPatchelfHook
      copyDesktopItems
    ];

    buildInputs = runtimeLibs;

    runtimeDeps =
      runtimeLibs
      ++ [
        pipewire
        pulseaudio
        wireplumber
        rnnoise-plugin
      ];

    makeWrapperArgs = [
      "--prefix PATH : ${lib.makeBinPath [pipewire pulseaudio wireplumber]}"
      "--set HYPRX_RNNOISE_PLUGIN ${rnnoisePlugin}"
      "--set HYPRX_HRIR_DIR ${placeholder "out"}/share/hyperx-cloud3s/hrir"
      "--set HYPRX_EXECUTABLE ${placeholder "out"}/bin/Ungenuity"
    ];

    desktopItems = [
      (makeDesktopItem {
        name = "hyperx-cloud3s-unofficial";
        desktopName = "HyperX Cloud III S Wireless - Unofficial";
        comment = "Unofficial Linux control panel and PipeWire DSP for the HyperX Cloud III S Wireless";
        exec = "Ungenuity";
        icon = "hyperx-cloud3s-unofficial";
        categories = [
          "AudioVideo"
          "Audio"
          "Settings"
          "HardwareSettings"
        ];
        startupWMClass = "ungenuity";
      })
    ];

    postInstall = ''
      install -Dm444 src/Ungenuity.App.Avalonia/Assets/Icons/ungenuity-256.png \
        "$out/share/icons/hicolor/256x256/apps/hyperx-cloud3s-unofficial.png"
      # Install under lib/udev/rules.d with an early number so TAG+="uaccess" is
      # set before 73-seat-late.rules runs the uaccess builtin.
      install -Dm444 linux/70-hyperx-cloud3s.rules \
        "$out/lib/udev/rules.d/70-hyperx-cloud3s.rules"
      install -Dm444 hrir/dtshx.wav \
        "$out/share/hyperx-cloud3s/hrir/dtshx.wav"
    '';

    postFixup = ''
      # Friendly command name alongside the upstream assembly executable.
      ln -sf Ungenuity "$out/bin/hyprx-cloud3s"
    '';

    meta = {
      description = "Unofficial Linux control panel, tray app and PipeWire DSP backend for the HyperX Cloud III S Wireless";
      homepage = "https://github.com/zhafribs/HyperX-Cloud-III-S-Wireless-Unofficial";
      license = lib.licenses.gpl3Only;
      platforms = lib.platforms.linux;
      mainProgram = "Ungenuity";
    };
  })
