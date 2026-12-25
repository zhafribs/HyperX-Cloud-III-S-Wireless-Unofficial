using Avalonia.Controls;
using Microsoft.Extensions.DependencyInjection;
using Ungenuity.App.Avalonia.Services.Fallback;
using Ungenuity.Core.Interfaces;
using Ungenuity.Hardware.Hid.Diagnostics;
using Ungenuity.Hardware.Hid.Drivers;
using Ungenuity.Hardware.Hid.Protocols;
using Ungenuity.Hardware.Hid.Registry;
using Ungenuity.Presentation.Services;
using Ungenuity.Presentation.ViewModels;
#if WINDOWS
using Ungenuity.Audio.Windows.Diagnostics;
using Ungenuity.Audio.Windows.Dsp;
using Ungenuity.Audio.Windows.Endpoints;
using Ungenuity.Audio.Windows.Input;
using Ungenuity.Audio.Windows.Profiles;
using Ungenuity.Audio.Windows.Spatial;
#else
using Ungenuity.Audio.Linux;
#endif

namespace Ungenuity.App.Avalonia.Services;

public static class AvaloniaCompositionRoot
{
    public static ServiceProvider BuildServiceProvider(
        bool hidTraceEnabled = false,
        Func<TopLevel?>? topLevelProvider = null,
        Action? requestShowWindow = null,
        Action? requestExitApplication = null,
        bool forceFallbackPlatform = false,
        string? fallbackProfileStorePath = null)
    {
        var services = new ServiceCollection();
        Func<TopLevel?> resolvedTopLevelProvider = topLevelProvider ?? (static () => null);

#if WINDOWS
        bool useWindowsLiveServices = !forceFallbackPlatform && OperatingSystem.IsWindows();
#else
        bool useWindowsLiveServices = false;
        if (!forceFallbackPlatform && OperatingSystem.IsLinux())
        {
            RegisterLinuxLiveServices(services, fallbackProfileStorePath);
        }
        else
        {
            RegisterFallbackPlatformServices(services, allowHidDiscovery: !forceFallbackPlatform, fallbackProfileStorePath);
        }
#endif

        services.AddSingleton<IHidTraceLogger>(_ => new FileHidTraceLogger(enabled: hidTraceEnabled));

#if WINDOWS
        if (useWindowsLiveServices)
        {
            RegisterWindowsLiveServices(services);
        }
        else
        {
            RegisterFallbackPlatformServices(services, allowHidDiscovery: !forceFallbackPlatform, fallbackProfileStorePath);
        }
#else
        _ = useWindowsLiveServices;
#endif

        services.AddSingleton<IAppSettingsStore>(_ =>
        {
            string? settingsPath = null;
            if (!string.IsNullOrWhiteSpace(fallbackProfileStorePath))
            {
                string? dir = Path.GetDirectoryName(Path.GetFullPath(fallbackProfileStorePath));
                if (!string.IsNullOrWhiteSpace(dir))
                {
                    settingsPath = Path.Combine(dir, "settings.json");
                }
            }

            return new JsonAppSettingsStore(settingsPath);
        });
        services.AddSingleton<IUpdateService>(_ =>
            forceFallbackPlatform || !useWindowsLiveServices
                ? new NoOpUpdateService(GitHubUpdateService.ResolveCurrentVersion())
                : new GitHubUpdateService());

        // Platform-agnostic Avalonia UI adapters & shared Presentation services/ViewModels
        services.AddSingleton<IUiDispatcher, AvaloniaUiDispatcher>();
        services.AddSingleton<IPeakMeterTimer, AvaloniaPeakMeterTimer>();
        services.AddSingleton<IFileDialogService>(_ => new AvaloniaFileDialogService(resolvedTopLevelProvider));
        services.AddSingleton<IPlatformShellService>(_ => new AvaloniaPlatformShellService(
            resolvedTopLevelProvider,
            requestShowWindow,
            requestExitApplication,
            enableWindowsStartup: useWindowsLiveServices || OperatingSystem.IsLinux()));
        services.AddSingleton<IProfileApplierService>(sp => new ProfileApplierService(
            sp.GetRequiredService<IDspConfigWriter>(),
            sp.GetRequiredService<ISpatialAudioService>(),
            sp.GetRequiredService<IAudioPrerequisitesChecker>()));

        services.AddSingleton<AudioEqViewModel>();
        services.AddSingleton<SpatialAudioViewModel>();
        services.AddSingleton<MicrophoneViewModel>();
        services.AddSingleton(sp => new UpdateViewModel(
            sp.GetRequiredService<IUpdateService>(),
            sp.GetRequiredService<IAppSettingsStore>(),
            sp.GetRequiredService<IPlatformShellService>(),
            sp.GetRequiredService<IUiDispatcher>(),
            startupCheckDelay: forceFallbackPlatform ? Timeout.InfiniteTimeSpan : null));
        services.AddSingleton(sp => new DeviceDiagnosticsViewModel(
            sp.GetRequiredService<IAudioPrerequisitesChecker>(),
            sp.GetRequiredService<IDspConfigWriter>(),
            sp.GetRequiredService<IPlatformShellService>(),
            sp.GetRequiredService<IProfileApplierService>(),
            sp.GetRequiredService<IUiDispatcher>(),
            fileDialogService: sp.GetRequiredService<IFileDialogService>(),
            hidTraceLogger: sp.GetRequiredService<IHidTraceLogger>(),
            appSettingsStore: sp.GetRequiredService<IAppSettingsStore>()));
        services.AddSingleton(sp => new MainViewModel(
            sp.GetRequiredService<IHeadsetDriver>(),
            sp.GetRequiredService<IProfileStore>(),
            sp.GetRequiredService<IAudioEndpointService>(),
            sp.GetRequiredService<IProfileApplierService>(),
            sp.GetRequiredService<IUiDispatcher>(),
            sp.GetRequiredService<AudioEqViewModel>(),
            sp.GetRequiredService<SpatialAudioViewModel>(),
            sp.GetRequiredService<MicrophoneViewModel>(),
            sp.GetRequiredService<DeviceDiagnosticsViewModel>(),
            driverDiscovery: sp.GetRequiredService<IHeadsetDriverDiscovery>(),
            platformShell: sp.GetRequiredService<IPlatformShellService>(),
            updates: sp.GetRequiredService<UpdateViewModel>(),
            appSettingsStore: sp.GetRequiredService<IAppSettingsStore>(),
            globalShortcutService: sp.GetRequiredService<IGlobalShortcutService>(),
            shortcutAudioCueService: sp.GetRequiredService<IShortcutAudioCueService>())
        {
            MicrophoneTabIndex = 2,
        });
        services.AddSingleton(sp => new MainWindow(sp.GetRequiredService<MainViewModel>()));

        return services.BuildServiceProvider();
    }

#if WINDOWS
    private static void RegisterWindowsLiveServices(IServiceCollection services)
    {
        services.AddSingleton(sp => new Cloud3WiredDriver(sp.GetRequiredService<IHidTraceLogger>()));
        services.AddSingleton(sp =>
        {
            var registry = HeadsetDriverRegistry.CreateDefault(sp.GetRequiredService<IHidTraceLogger>());
            registry.Register(
                Cloud3WiredPacketBuilder.VendorId,
                Cloud3WiredPacketBuilder.ProductId,
                Cloud3WiredDriver.DefaultDisplayName,
                Cloud3WiredDriver.SupportedCapabilities,
                () => sp.GetRequiredService<Cloud3WiredDriver>(),
                priority: 0);
            return registry;
        });
        services.AddSingleton<IHeadsetDriver>(sp =>
            sp.GetRequiredService<HeadsetDriverRegistry>()
                .CreateDriver(Cloud3WiredPacketBuilder.VendorId, Cloud3WiredPacketBuilder.ProductId));
        services.AddSingleton<IHeadsetDriverDiscovery>(sp =>
            new SafeHeadsetDriverDiscovery(sp.GetRequiredService<HeadsetDriverRegistry>()));

        services.AddSingleton<EqualizerApoConfigWriter>();
        services.AddSingleton<IDspConfigWriter>(sp => sp.GetRequiredService<EqualizerApoConfigWriter>());
        services.AddSingleton<IProcessRunner, ProcessRunner>();
        services.AddSingleton<SpatialAudioService>(sp => new SpatialAudioService(sp.GetRequiredService<IProcessRunner>()));
        services.AddSingleton<ISpatialAudioService>(sp => sp.GetRequiredService<SpatialAudioService>());
        services.AddSingleton<AudioPrerequisitesChecker>(sp => new AudioPrerequisitesChecker(
            sp.GetRequiredService<EqualizerApoConfigWriter>(),
            sp.GetRequiredService<SpatialAudioService>()));
        services.AddSingleton<IAudioPrerequisitesChecker>(sp => sp.GetRequiredService<AudioPrerequisitesChecker>());
        services.AddSingleton<WindowsAudioEndpointService>();
        services.AddSingleton<IAudioEndpointService>(sp => sp.GetRequiredService<WindowsAudioEndpointService>());
        services.AddSingleton<WindowsRawInputShortcutService>();
        services.AddSingleton<IGlobalShortcutService>(sp => sp.GetRequiredService<WindowsRawInputShortcutService>());
        services.AddSingleton<WindowsShortcutAudioCueService>();
        services.AddSingleton<IShortcutAudioCueService>(sp => sp.GetRequiredService<WindowsShortcutAudioCueService>());
        services.AddSingleton<JsonProfileStore>();
        services.AddSingleton<IProfileStore>(sp => sp.GetRequiredService<JsonProfileStore>());
    }
#endif

#if !WINDOWS
    private static void RegisterLinuxLiveServices(IServiceCollection services, string? fallbackProfileStorePath)
    {
        services.AddSingleton<IHeadsetDriver, DisconnectedHeadsetDriver>();
        services.AddSingleton<IHeadsetDriverDiscovery>(sp =>
            new SafeHeadsetDriverDiscovery(HeadsetDriverRegistry.CreateDefault(sp.GetRequiredService<IHidTraceLogger>())));

        services.AddSingleton<IDspConfigWriter, LinuxPipeWireDspConfigWriter>();
        services.AddSingleton<ISpatialAudioService, LinuxSpatialAudioService>();
        services.AddSingleton<IAudioPrerequisitesChecker, LinuxAudioPrerequisitesChecker>();
        services.AddSingleton<IAudioEndpointService, LinuxAudioEndpointService>();
        services.AddSingleton<IGlobalShortcutService, NoOpGlobalShortcutService>();
        services.AddSingleton<IShortcutAudioCueService>(NoOpShortcutAudioCueService.Instance);
        services.AddSingleton<IProfileStore>(_ => new FallbackJsonProfileStore(fallbackProfileStorePath));
    }
#endif

    private static void RegisterFallbackPlatformServices(
        IServiceCollection services,
        bool allowHidDiscovery,
        string? fallbackProfileStorePath)
    {
        services.AddSingleton<IHeadsetDriver, DisconnectedHeadsetDriver>();
        services.AddSingleton<IHeadsetDriverDiscovery>(sp => allowHidDiscovery
            ? new SafeHeadsetDriverDiscovery(HeadsetDriverRegistry.CreateDefault(sp.GetRequiredService<IHidTraceLogger>()))
            : new SafeHeadsetDriverDiscovery(inner: null));

        services.AddSingleton<IDspConfigWriter, NoOpDspConfigWriter>();
        services.AddSingleton<ISpatialAudioService, NoOpSpatialAudioService>();
        services.AddSingleton<IAudioPrerequisitesChecker, NoOpAudioPrerequisitesChecker>();
        services.AddSingleton<IAudioEndpointService, NoOpAudioEndpointService>();
        services.AddSingleton<IGlobalShortcutService, NoOpGlobalShortcutService>();
        services.AddSingleton<IShortcutAudioCueService>(NoOpShortcutAudioCueService.Instance);
        services.AddSingleton<IProfileStore>(_ => new FallbackJsonProfileStore(fallbackProfileStorePath));
    }
}
