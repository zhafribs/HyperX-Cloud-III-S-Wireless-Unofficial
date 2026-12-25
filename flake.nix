{
  description = "HyperX Cloud III S Wireless - Unofficial: Linux desktop control panel, tray app and PipeWire DSP";

  inputs.nixpkgs.url = "github:NixOS/nixpkgs/nixos-unstable";

  outputs = {
    self,
    nixpkgs,
  }: let
    systems = ["x86_64-linux" "aarch64-linux"];
    forAllSystems = nixpkgs.lib.genAttrs systems;
    pkgsFor = system: import nixpkgs {inherit system;};

    packageFor = system: let
      pkgs = pkgsFor system;
    in
      pkgs.callPackage ./nix/package.nix {};

    devShellFor = system: let
      pkgs = pkgsFor system;
      libs = with pkgs; [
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
        (lib.getLib stdenv.cc.cc)
        pipewire
        pulseaudio
        wireplumber
        rnnoise-plugin
      ];
    in
      pkgs.mkShell {
        packages = [
          pkgs.dotnet-sdk_10
          pkgs.pipewire
          pkgs.pulseaudio
          pkgs.wireplumber
          pkgs.rnnoise-plugin
        ];
        buildInputs = libs;
        LD_LIBRARY_PATH = pkgs.lib.makeLibraryPath libs;
        HYPRX_RNNOISE_PLUGIN = "${pkgs.rnnoise-plugin}/lib/ladspa/librnnoise_ladspa.so";
        DOTNET_CLI_TELEMETRY_OPTOUT = "1";
        DOTNET_NOLOGO = "1";
      };
  in {
    packages = forAllSystems (system: {
      default = packageFor system;
      hyperx-cloud3s-unofficial = packageFor system;
      fetch-deps = (packageFor system).fetch-deps;
    });

    apps = forAllSystems (system: {
      default = {
        type = "app";
        program = "${self.packages.${system}.default}/bin/Ungenuity";
      };
    });

    devShells = forAllSystems (system: {
      default = devShellFor system;
    });

    formatter = forAllSystems (system: (pkgsFor system).alejandra);

    overlays.default = final: prev: {
      hyperx-cloud3s-unofficial = final.callPackage ./nix/package.nix {};
    };

    nixosModules.default = import ./nix/module.nix;
  };
}
