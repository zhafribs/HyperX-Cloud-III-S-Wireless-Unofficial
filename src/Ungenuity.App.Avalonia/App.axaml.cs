using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Threading;
using Ungenuity.Core.Models.Shortcuts;
using Microsoft.Extensions.DependencyInjection;
using Ungenuity.App.Avalonia.Services;
using Ungenuity.App.Avalonia.ViewModels;
using Ungenuity.App.Avalonia.Views;
using Ungenuity.Presentation.Services;
using Ungenuity.Presentation.ViewModels;

namespace Ungenuity.App.Avalonia;

public sealed class App : Application
{
    private static SingleInstanceCoordinator? s_singleInstanceCoordinator;

    private ServiceProvider? _serviceProvider;
    private IUiDispatcher? _uiDispatcher;
    private MainViewModel? _mainViewModel;
    private MainWindow? _mainWindow;
    private AvaloniaTrayService? _trayService;
    private PosixSignalRegistration? _sigTermRegistration;
    private PosixSignalRegistration? _sigIntRegistration;
    private bool _isExiting;

    internal static void SetSingleInstanceCoordinator(SingleInstanceCoordinator coordinator)
    {
        ArgumentNullException.ThrowIfNull(coordinator);
        s_singleInstanceCoordinator = coordinator;
    }

    internal static void ReleaseSingleInstanceCoordinator()
    {
        SingleInstanceCoordinator? coordinator = Interlocked.Exchange(ref s_singleInstanceCoordinator, null);
        coordinator?.Dispose();
    }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            AvaloniaCommandLineOptions options = AvaloniaCommandLineOptions.Parse(desktop.Args);
            if (options.ShowDesignGallery)
            {
                desktop.MainWindow = new Window
                {
                    Title = "Cloud III S Control — Design System Gallery",
                    Icon = AvaloniaTrayIconFactory.CreateAppWindowIcon(this),
                    Width = 1280,
                    Height = 800,
                    MinWidth = 1060,
                    MinHeight = 720,
                    WindowStartupLocation = WindowStartupLocation.CenterScreen,
                    Background = TryGetResource("BgBase", ActualThemeVariant, out object? bg) && bg is IBrush brush
                        ? brush
                        : null,
                    Content = new DesignGalleryView
                    {
                        DataContext = new DesignGalleryViewModel(),
                    },
                };

                base.OnFrameworkInitializationCompleted();
                return;
            }

            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            _serviceProvider = AvaloniaCompositionRoot.BuildServiceProvider(
                hidTraceEnabled: options.EnableHidTrace,
                topLevelProvider: () => _mainWindow,
                requestShowWindow: BringWindowToFront,
                requestExitApplication: () =>
                {
                    void ShutdownOnUi()
                    {
                        if (_mainWindow is not null)
                        {
                            _mainWindow.MinimizeToTrayOnClose = false;
                        }

                        desktop.Shutdown(0);
                    }

                    if (Dispatcher.UIThread.CheckAccess())
                    {
                        ShutdownOnUi();
                    }
                    else
                    {
                        Dispatcher.UIThread.Post(ShutdownOnUi);
                    }
                });

            _uiDispatcher = _serviceProvider.GetRequiredService<IUiDispatcher>();
            _mainViewModel = _serviceProvider.GetRequiredService<MainViewModel>();
            _trayService = new AvaloniaTrayService(
                this,
                _mainViewModel,
                () => _mainWindow,
                _serviceProvider.GetRequiredService<IPlatformShellService>());

            desktop.ShutdownRequested += OnDesktopShutdownRequested;
            desktop.Exit += OnDesktopExit;

            if (OperatingSystem.IsLinux())
            {
                _sigTermRegistration = PosixSignalRegistration.Create(PosixSignal.SIGTERM, ctx =>
                {
                    ctx.Cancel = true;
                    Dispatcher.UIThread.Post(() => desktop.Shutdown(0));
                });
                _sigIntRegistration = PosixSignalRegistration.Create(PosixSignal.SIGINT, ctx =>
                {
                    ctx.Cancel = true;
                    Dispatcher.UIThread.Post(() => desktop.Shutdown(0));
                });
            }

            if (!options.StartMinimized)
            {
                desktop.MainWindow = EnsureMainWindowCreated();
            }

            s_singleInstanceCoordinator?.StartListening(
                _uiDispatcher,
                BringWindowToFront,
                command => HandleControlCommand(desktop, command));

            Dispatcher.UIThread.Post(() => _ = RunPostShowInitializationAsync(), DispatcherPriority.Background);
        }

        base.OnFrameworkInitializationCompleted();
    }

    private MainWindow EnsureMainWindowCreated()
    {
        if (_mainWindow is not null)
        {
            return _mainWindow;
        }

        if (_serviceProvider is null)
        {
            throw new InvalidOperationException("Application service provider is not initialized.");
        }

        MainWindow window = _serviceProvider.GetRequiredService<MainWindow>();
        window.Icon = AvaloniaTrayIconFactory.CreateAppWindowIcon(this);
        window.MinimizeToTrayOnClose = true;
        _mainWindow = window;

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop && desktop.MainWindow is null)
        {
            desktop.MainWindow = window;
        }

        return window;
    }

    private async Task RunPostShowInitializationAsync()
    {
        if (_mainViewModel is null || _isExiting)
        {
            return;
        }

        try
        {
            using var startupCts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await Task.Run(() => _mainViewModel.InitializeAsync(startupCts.Token), startupCts.Token);
            StartupLogger.Log("Avalonia PostShowInitialization completed.");
        }
        catch (OperationCanceledException ex)
        {
            StartupLogger.LogException("AvaloniaPostShowInitializationTimeout", ex);
            SurfaceStartupBanner(
                "Initialization Timed Out",
                "Background headset or audio initialization took longer than expected. You can reconnect from Headset & Sidetone.");
        }
        catch (Exception ex)
        {
            StartupLogger.LogException("AvaloniaPostShowInitialization", ex);
            SurfaceStartupBanner("Initialization Warning", ex.Message);
        }
    }

    private void SurfaceStartupBanner(string title, string message)
    {
        if (_mainViewModel is null || _isExiting)
        {
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (_mainViewModel is null || _isExiting)
            {
                return;
            }

            _mainViewModel.StatusBannerTitle = title;
            _mainViewModel.StatusBannerMessage = message;
            _mainViewModel.IsStatusBannerError = true;
            _mainViewModel.IsStatusBannerOpen = true;
        });
    }

    private void HandleControlCommand(IClassicDesktopStyleApplicationLifetime desktop, byte command)
    {
        if (_isExiting)
        {
            return;
        }

        switch (command)
        {
            case SingleInstanceCommands.Quit:
                if (_mainWindow is not null)
                {
                    _mainWindow.MinimizeToTrayOnClose = false;
                }

                desktop.Shutdown(0);
                return;

            case SingleInstanceCommands.ToggleMicMute:
                _ = ExecuteControlActionAsync(ShortcutAction.ToggleMicMute);
                return;

            case SingleInstanceCommands.ToggleSidetone:
                _ = ExecuteControlActionAsync(ShortcutAction.ToggleSidetone);
                return;

            case SingleInstanceCommands.ToggleEqBypass:
                _ = ExecuteControlActionAsync(ShortcutAction.ToggleEqBypass);
                return;

            case SingleInstanceCommands.ToggleRnNoise:
                _ = ExecuteControlActionAsync(ShortcutAction.ToggleRnNoise);
                return;
        }
    }

    private async Task ExecuteControlActionAsync(ShortcutAction action)
    {
        try
        {
            if (_mainViewModel is not null && !_isExiting)
            {
                await _mainViewModel.ExecuteShortcutActionAsync(action).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            StartupLogger.LogException("ControlCommand", ex);
        }
    }

    private void BringWindowToFront()
    {
        if (_isExiting)
        {
            return;
        }

        void ActivateOnUi()
        {
            if (_isExiting || _serviceProvider is null)
            {
                return;
            }

            MainWindow window = EnsureMainWindowCreated();
            window.ShowInTaskbar = true;

            if (window.WindowState == WindowState.Minimized)
            {
                window.WindowState = WindowState.Normal;
            }

            if (!window.IsVisible)
            {
                window.Show();
            }

            if (OperatingSystem.IsWindows())
            {
                bool previousTopmost = window.Topmost;
                window.Topmost = true;
                window.Activate();
                window.Topmost = previousTopmost;
            }
            else
            {
                window.Activate();
            }

            window.Focus();
        }

        if (_uiDispatcher is not null)
        {
            _uiDispatcher.Invoke(ActivateOnUi);
        }
        else
        {
            Dispatcher.UIThread.Post(ActivateOnUi);
        }
    }

    private void OnDesktopShutdownRequested(object? sender, ShutdownRequestedEventArgs e)
    {
        if (_mainWindow is not null)
        {
            _mainWindow.MinimizeToTrayOnClose = false;
        }
    }

    private void OnDesktopExit(object? sender, ControlledApplicationLifetimeExitEventArgs e)
    {
        if (_isExiting)
        {
            return;
        }

        _isExiting = true;

        _sigTermRegistration?.Dispose();
        _sigTermRegistration = null;
        _sigIntRegistration?.Dispose();
        _sigIntRegistration = null;

        _trayService?.Dispose();
        _trayService = null;

        if (_mainViewModel is not null)
        {
            _mainViewModel.OnWindowVisibilityChanged(false);
            _mainViewModel.Dispose();
            _mainViewModel = null;
        }

        _mainWindow = null;
        _uiDispatcher = null;

        if (_serviceProvider is not null)
        {
            ServiceProvider provider = _serviceProvider;
            _serviceProvider = null;
            try
            {
                if (!Task.Run(() => provider.DisposeAsync().AsTask()).Wait(TimeSpan.FromSeconds(3)))
                {
                    StartupLogger.Log("AvaloniaServiceProviderDisposeAsync timed out after 3s during exit.");
                }
            }
            catch (Exception ex)
            {
                StartupLogger.LogException("AvaloniaServiceProviderDisposeAsync", ex);
            }
        }

        ReleaseSingleInstanceCoordinator();
    }
}
