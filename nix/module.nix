{
  config,
  lib,
  pkgs,
  ...
}: let
  cfg = config.hardware.hyperx-cloud3s-unofficial;
in {
  options.hardware.hyperx-cloud3s-unofficial = {
    enable = lib.mkEnableOption "HyperX Cloud III S Wireless - Unofficial desktop app and udev rules";

    package = lib.mkOption {
      type = lib.types.package;
      default = pkgs.callPackage ./package.nix {};
      defaultText = lib.literalExpression "pkgs.callPackage ./nix/package.nix { }";
      description = "The HyperX Cloud III S Wireless - Unofficial package to install.";
    };

    kernelQuirk = lib.mkOption {
      type = lib.types.bool;
      default = true;
      description = ''
        Apply the usbcore "r" quirk for the Cloud III S Wireless dongles (03f0:06be and
        03f0:02cc). Required on recent kernels so the dongle forwards headset replies
        (battery, settings read-back) after its first enumeration. Takes effect after a
        reboot, or after writing the quirk to /sys/module/usbcore/parameters/quirks and
        replugging the dongle.
      '';
    };

    installUdevRules = lib.mkOption {
      type = lib.types.bool;
      default = true;
      description = "Install udev rules granting the active desktop user access to the headset hidraw devices.";
    };
  };

  config = lib.mkIf cfg.enable {
    environment.systemPackages = [cfg.package];

    services.udev.extraRules = lib.mkIf cfg.installUdevRules ''
      # HyperX Cloud III S Wireless (2.4 GHz dongle revisions)
      SUBSYSTEM=="hidraw", ATTRS{idVendor}=="03f0", ATTRS{idProduct}=="06be", TAG+="uaccess"
      SUBSYSTEM=="hidraw", ATTRS{idVendor}=="03f0", ATTRS{idProduct}=="02cc", TAG+="uaccess"
    '';

    boot.kernelParams = lib.optionals cfg.kernelQuirk [
      "usbcore.quirks=03f0:06be:r,03f0:02cc:r"
    ];
  };
}
