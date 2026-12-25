namespace Ungenuity.Audio.Linux;

/// <summary>
/// Resolves Linux-specific paths and helper binaries for the PipeWire audio backend.
/// </summary>
internal static class LinuxAudioEnvironment
{
    public const string RuntimePrefix = "effect_input.hyprx_";
    public const string PlaybackVirtualSink = "effect_input.hyprx_playback";
    public const string MicVirtualSource = "hyprx_mic";

    public static string ConfigDirectory
    {
        get
        {
            string? xdgConfigHome = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
            if (!string.IsNullOrWhiteSpace(xdgConfigHome))
            {
                return Path.Combine(xdgConfigHome.Trim(), "hyprx-cloud3s");
            }

            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(home, ".config", "hyprx-cloud3s");
        }
    }

    public static string RuntimeDirectory
    {
        get
        {
            string? xdgRuntimeDir = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
            if (!string.IsNullOrWhiteSpace(xdgRuntimeDir))
            {
                return Path.Combine(xdgRuntimeDir.Trim(), "hyprx-cloud3s");
            }

            return Path.Combine(Path.GetTempPath(), $"hyprx-cloud3s-{Environment.ProcessId}");
        }
    }

    public static string? FindExecutable(string name, string? environmentOverride = null)
    {
        if (!string.IsNullOrWhiteSpace(environmentOverride))
        {
            string overridePath = environmentOverride.Trim();
            if (Path.IsPathRooted(overridePath))
            {
                return File.Exists(overridePath) ? overridePath : null;
            }

            name = overridePath;
        }

        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv))
        {
            return null;
        }

        foreach (string directory in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string candidate = Path.Combine(directory.Trim(), name);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    public static string? PactlPath => FindExecutable("pactl", Environment.GetEnvironmentVariable("HYPRX_PACTL"));
    public static string? ParecPath => FindExecutable("parec", Environment.GetEnvironmentVariable("HYPRX_PAREC"));
    public static string? PipewirePath => FindExecutable("pipewire", Environment.GetEnvironmentVariable("HYPRX_PIPEWIRE"));

    public static string? ResolveBundledHrirPath(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return null;
        }

        var directories = new List<string>();
        string? envDir = Environment.GetEnvironmentVariable("HYPRX_HRIR_DIR");
        if (!string.IsNullOrWhiteSpace(envDir))
        {
            directories.Add(envDir.Trim());
        }

        string baseDirectory = AppContext.BaseDirectory;
        directories.Add(Path.Combine(baseDirectory, "hrir"));
        directories.Add(Path.GetFullPath(Path.Combine(baseDirectory, "..", "..", "share", "hyperx-cloud3s", "hrir")));
        directories.Add(Path.Combine(baseDirectory, "share", "hyperx-cloud3s", "hrir"));

        foreach (string directory in directories)
        {
            string candidate = Path.Combine(directory, Path.GetFileName(fileName));
            if (File.Exists(candidate))
            {
                return Path.GetFullPath(candidate);
            }
        }

        return null;
    }

    public static string? ResolveRnNoisePlugin()
    {
        string? explicitPath = Environment.GetEnvironmentVariable("HYPRX_RNNOISE_PLUGIN");
        if (!string.IsNullOrWhiteSpace(explicitPath) && File.Exists(explicitPath.Trim()))
        {
            return Path.GetFullPath(explicitPath.Trim());
        }

        var candidates = new List<string>
        {
            "/run/current-system/sw/lib/ladspa/librnnoise_ladspa.so",
            "/usr/lib/ladspa/librnnoise_ladspa.so",
            "/usr/lib64/ladspa/librnnoise_ladspa.so",
            "/usr/local/lib/ladspa/librnnoise_ladspa.so",
        };

        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        candidates.Add(Path.Combine(home, ".nix-profile", "lib", "ladspa", "librnnoise_ladspa.so"));
        candidates.Add(Path.Combine(home, ".local", "lib", "ladspa", "librnnoise_ladspa.so"));

        string? ldLibraryPath = Environment.GetEnvironmentVariable("LD_LIBRARY_PATH");
        if (!string.IsNullOrWhiteSpace(ldLibraryPath))
        {
            foreach (string dir in ldLibraryPath.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                candidates.Add(Path.Combine(dir.Trim(), "ladspa", "librnnoise_ladspa.so"));
            }
        }

        foreach (string candidate in candidates)
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }
}
