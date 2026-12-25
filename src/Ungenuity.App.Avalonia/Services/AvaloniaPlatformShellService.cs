using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using Ungenuity.Presentation.Services;
#if WINDOWS
using System.Security;
using Microsoft.Win32;
#endif

namespace Ungenuity.App.Avalonia.Services;

public sealed class AvaloniaPlatformShellService : IPlatformShellService
{
    public const string MinimizedArgument = AvaloniaCommandLineOptions.MinimizedArgument;
    public const string LinuxDesktopFileName = "hyperx-cloud3s-unofficial.desktop";

    private readonly Func<TopLevel?> _topLevelProvider;
    private readonly Action? _onShowMainWindow;
    private readonly Action? _onExitApplication;
    private readonly bool _enableStartupIntegration;
    private readonly string _executablePath;
    private readonly bool _useLinuxAutostart;
    private readonly string? _linuxAutostartDirectory;
#if WINDOWS
    internal const string DefaultRunRegistrySubKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    internal const string ValueName = "Ungenuity";
    internal const string LegacyValueName = "CloudControl";

    private readonly string _runRegistrySubKey;
#endif

    public AvaloniaPlatformShellService(
        Func<TopLevel?> topLevelProvider,
        Action? onShowMainWindow = null,
        Action? onExitApplication = null,
        bool enableWindowsStartup = true,
        string? executablePathOverride = null,
        string? runRegistrySubKeyOverride = null,
        string? linuxAutostartDirectoryOverride = null,
        bool? isLinuxOverride = null)
    {
        _topLevelProvider = topLevelProvider ?? throw new ArgumentNullException(nameof(topLevelProvider));
        _onShowMainWindow = onShowMainWindow;
        _onExitApplication = onExitApplication;
        _enableStartupIntegration = enableWindowsStartup;
        _executablePath = ResolveExecutablePath(executablePathOverride);
        _useLinuxAutostart = isLinuxOverride ?? (!string.IsNullOrWhiteSpace(linuxAutostartDirectoryOverride) || OperatingSystem.IsLinux());
        _linuxAutostartDirectory = !string.IsNullOrWhiteSpace(linuxAutostartDirectoryOverride)
            ? Path.GetFullPath(linuxAutostartDirectoryOverride.Trim())
            : _useLinuxAutostart
                ? ResolveDefaultLinuxAutostartDirectory()
                : null;
#if WINDOWS
        _runRegistrySubKey = string.IsNullOrWhiteSpace(runRegistrySubKeyOverride)
            ? DefaultRunRegistrySubKey
            : runRegistrySubKeyOverride.Trim();
#else
        _ = runRegistrySubKeyOverride;
#endif
    }

    internal string ExecutablePath => _executablePath;

    public bool SupportsLaunchOnStartup
    {
        get
        {
            if (!_enableStartupIntegration)
            {
                return false;
            }

            if (_useLinuxAutostart && !string.IsNullOrWhiteSpace(_linuxAutostartDirectory))
            {
                return true;
            }

#if WINDOWS
            return OperatingSystem.IsWindows();
#else
            return false;
#endif
        }
    }

    public static string FormatWindowsStartupCommand(string executablePath, bool startMinimized)
    {
        string normalized = (executablePath ?? string.Empty).Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return string.Empty;
        }

        return startMinimized
            ? $"\"{normalized}\" {MinimizedArgument}"
            : $"\"{normalized}\"";
    }

    public static string FormatLinuxDesktopEntry(string executablePath, bool startMinimized)
    {
        string execCommand = FormatWindowsStartupCommand(executablePath, startMinimized);
        return string.Join(
            '\n',
            "[Desktop Entry]",
            "Type=Application",
            "Name=HyperX Cloud III S Wireless - Unofficial",
            "Comment=Unofficial Linux control panel for the HyperX Cloud III S Wireless",
            $"Exec={execCommand}",
            "Icon=hyperx-cloud3s-unofficial",
            "Terminal=false",
            "X-GNOME-Autostart-enabled=true",
            string.Empty);
    }

    public bool IsLaunchOnStartupEnabled()
    {
        if (!SupportsLaunchOnStartup)
        {
            return false;
        }

        if (_useLinuxAutostart && !string.IsNullOrWhiteSpace(_linuxAutostartDirectory))
        {
            string desktopPath = Path.Combine(_linuxAutostartDirectory, LinuxDesktopFileName);
            return File.Exists(desktopPath);
        }

#if WINDOWS
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(_runRegistrySubKey, writable: false);
            if (key?.GetValue(LegacyValueName) is not null)
            {
                TryRemoveLegacyValue();
            }

            return key?.GetValue(ValueName) is string value && !string.IsNullOrWhiteSpace(value);
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
#else
        return false;
#endif
    }

    public void SetLaunchOnStartupEnabled(bool enabled) =>
        SetLaunchOnStartupEnabled(enabled, startMinimized: false);

    public void SetLaunchOnStartupEnabled(bool enabled, bool startMinimized)
    {
        if (!SupportsLaunchOnStartup)
        {
            return;
        }

        if (_useLinuxAutostart && !string.IsNullOrWhiteSpace(_linuxAutostartDirectory))
        {
            SetLinuxAutostartEnabled(_linuxAutostartDirectory, enabled, startMinimized);
            return;
        }

#if WINDOWS
        using RegistryKey key = Registry.CurrentUser.CreateSubKey(_runRegistrySubKey, writable: true)
            ?? throw new InvalidOperationException($"Unable to open HKCU\\{_runRegistrySubKey}.");

        key.DeleteValue(LegacyValueName, throwOnMissingValue: false);

        if (enabled)
        {
            if (string.IsNullOrWhiteSpace(_executablePath))
            {
                throw new InvalidOperationException("Cannot register Windows startup because the application executable path could not be resolved.");
            }

            string command = FormatWindowsStartupCommand(_executablePath, startMinimized);
            key.SetValue(ValueName, command, RegistryValueKind.String);
        }
        else
        {
            key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
#endif
    }

    public Task CopyTextToClipboardAsync(string text, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested ||
            string.IsNullOrEmpty(text) ||
            global::Avalonia.Application.Current is null)
        {
            return Task.CompletedTask;
        }

        return Dispatcher.UIThread.InvokeAsync(async () =>
        {
            IClipboard? clipboard = _topLevelProvider()?.Clipboard;
            if (clipboard is not null)
            {
                await clipboard.SetTextAsync(text);
            }
        });
    }

    public void RequestShowMainWindow() => _onShowMainWindow?.Invoke();

    public void RequestExitApplication() => _onExitApplication?.Invoke();

    public bool TryLaunchExternalFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return false;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = filePath,
                UseShellExecute = true,
            });
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            return false;
        }
    }

    public bool TryOpenUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) ||
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = uri.AbsoluteUri,
                UseShellExecute = true,
            });
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            return false;
        }
    }

    public bool TryLaunchProcess(string filePath, string arguments)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return false;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = filePath,
                Arguments = arguments ?? string.Empty,
                UseShellExecute = true,
            });
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            return false;
        }
    }

    private void SetLinuxAutostartEnabled(string autostartDir, bool enabled, bool startMinimized)
    {
        string desktopPath = Path.Combine(autostartDir, LinuxDesktopFileName);
        if (!enabled)
        {
            if (File.Exists(desktopPath))
            {
                File.Delete(desktopPath);
            }

            return;
        }

        if (string.IsNullOrWhiteSpace(_executablePath))
        {
            throw new InvalidOperationException("Cannot register autostart because the application executable path could not be resolved.");
        }

        Directory.CreateDirectory(autostartDir);
        string content = FormatLinuxDesktopEntry(_executablePath, startMinimized);
        string tempPath = Path.Combine(autostartDir, $"{LinuxDesktopFileName}.{Guid.NewGuid():N}.tmp");
        byte[] payload = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(content);

        try
        {
            using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                stream.Write(payload, 0, payload.Length);
                stream.Flush(flushToDisk: true);
            }

            File.Move(tempPath, desktopPath, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch
            {
                // Best-effort cleanup of temp file.
            }

            throw;
        }
    }

    private static string ResolveDefaultLinuxAutostartDirectory()
    {
        string? xdgConfigHome = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        if (!string.IsNullOrWhiteSpace(xdgConfigHome))
        {
            return Path.Combine(xdgConfigHome.Trim(), "autostart");
        }

        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(home, ".config", "autostart");
    }

    private static string ResolveExecutablePath(string? executablePathOverride)
    {
        string? resolved = Environment.GetEnvironmentVariable("HYPRX_EXECUTABLE");
        if (string.IsNullOrWhiteSpace(resolved))
        {
            resolved = !string.IsNullOrWhiteSpace(executablePathOverride)
                ? executablePathOverride.Trim().Trim('"')
                : Environment.ProcessPath;
        }

        if (string.IsNullOrWhiteSpace(resolved) && !string.IsNullOrWhiteSpace(AppContext.BaseDirectory))
        {
            string exeCandidate = Path.Combine(AppContext.BaseDirectory, "Ungenuity.exe");
            if (File.Exists(exeCandidate))
            {
                resolved = exeCandidate;
            }
        }

        return resolved?.Trim().Trim('"') ?? string.Empty;
    }

#if WINDOWS
    private void TryRemoveLegacyValue()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(_runRegistrySubKey, writable: true);
            key?.DeleteValue(LegacyValueName, throwOnMissingValue: false);
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            // Best-effort cleanup of legacy CloudControl Run entry.
        }
    }
#endif
}
