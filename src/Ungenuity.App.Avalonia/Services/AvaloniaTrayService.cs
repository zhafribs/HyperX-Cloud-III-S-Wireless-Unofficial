using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using CommunityToolkit.Mvvm.Input;
using Ungenuity.Presentation.Services;
using Ungenuity.Presentation.ViewModels;

namespace Ungenuity.App.Avalonia.Services;

/// <summary>
/// Wires Avalonia's native <see cref="TrayIcon"/> with the simplified 3-bar monochrome mark,
/// Open/Show toggle (supporting lazy MainWindow creation), live device status, quick profile switching, and Exit command.
/// </summary>
public sealed class AvaloniaTrayService : IDisposable
{
    private readonly Application _application;
    private readonly MainViewModel _mainViewModel;
    private readonly Func<Window?> _mainWindowProvider;
    private readonly IPlatformShellService _platformShell;
    private readonly TrayIcon _trayIcon;
    private readonly NativeMenuItem _statusMenuItem;
    private readonly NativeMenu _profilesSubmenu;
    private readonly NativeMenuItem? _customKeybindsMenuItem;
    private bool _disposed;

    public AvaloniaTrayService(
        Application application,
        MainViewModel mainViewModel,
        Func<Window?> mainWindowProvider,
        IPlatformShellService platformShell)
    {
        _application = application ?? throw new ArgumentNullException(nameof(application));
        _mainViewModel = mainViewModel ?? throw new ArgumentNullException(nameof(mainViewModel));
        _mainWindowProvider = mainWindowProvider ?? throw new ArgumentNullException(nameof(mainWindowProvider));
        _platformShell = platformShell ?? throw new ArgumentNullException(nameof(platformShell));

        var openItem = new NativeMenuItem("Open Cloud III S Control")
        {
            Command = new RelayCommand(OpenMainWindow),
        };

        _statusMenuItem = new NativeMenuItem(_mainViewModel.TrayToolTip)
        {
            IsEnabled = false,
        };

        _profilesSubmenu = new NativeMenu();
        var profilesItem = new NativeMenuItem("Profiles")
        {
            Menu = _profilesSubmenu,
        };

        var exitItem = new NativeMenuItem("Exit")
        {
            Command = _mainViewModel.ExitApplicationCommand,
        };

        var menu = new NativeMenu();
        menu.Items.Add(openItem);
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(_statusMenuItem);
        menu.Items.Add(profilesItem);
        if (_mainViewModel.IsShortcutsSupported)
        {
            _customKeybindsMenuItem = new NativeMenuItem("Custom Keybinds")
            {
                ToggleType = MenuItemToggleType.CheckBox,
                IsChecked = _mainViewModel.IsShortcutsEnabled,
                Command = _mainViewModel.ToggleShortcutsEnabledCommand,
            };
            menu.Items.Add(_customKeybindsMenuItem);
        }
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(exitItem);

        _trayIcon = new TrayIcon
        {
            Icon = AvaloniaTrayIconFactory.CreateTrayIcon(_application),
            ToolTipText = _mainViewModel.TrayToolTip,
            Menu = menu,
            IsVisible = false,
        };
        _trayIcon.Clicked += OnTrayIconClicked;

        _mainViewModel.PropertyChanged += OnMainViewModelPropertyChanged;
        _mainViewModel.DeviceDiagnostics.PropertyChanged += OnDeviceDiagnosticsPropertyChanged;
        _mainViewModel.TrayProfileItems.CollectionChanged += OnTrayProfilesCollectionChanged;
        RebuildProfileMenuItems();

        TrayIcon.SetIcons(_application, [_trayIcon]);
        UpdateTrayVisibility();
    }

    private void OnDeviceDiagnosticsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        if (e.PropertyName is nameof(DeviceDiagnosticsViewModel.IsConnected)
            or nameof(DeviceDiagnosticsViewModel.ConnectionState)
            or null)
        {
            UpdateTrayVisibility();
        }
    }

    private void UpdateTrayVisibility()
    {
        // The tray icon appears only while a headset is connected; the window remains the
        // entry point when nothing is attached.
        _trayIcon.IsVisible = _mainViewModel.DeviceDiagnostics.IsConnected;
    }

    private void OnTrayIconClicked(object? sender, EventArgs e) => ToggleWindowVisibility();

    private void OpenMainWindow()
    {
        if (_disposed)
        {
            return;
        }

        _platformShell.RequestShowMainWindow();
    }

    private void ToggleWindowVisibility()
    {
        if (_disposed)
        {
            return;
        }

        Window? mainWindow = _mainWindowProvider();
        if (mainWindow is not null && mainWindow.IsVisible && mainWindow.WindowState != WindowState.Minimized)
        {
            mainWindow.Hide();
            return;
        }

        _platformShell.RequestShowMainWindow();
    }

    private void OnMainViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        if (e.PropertyName is nameof(MainViewModel.TrayToolTip) or null)
        {
            _trayIcon.ToolTipText = _mainViewModel.TrayToolTip;
            _statusMenuItem.Header = _mainViewModel.TrayToolTip;
        }

        if (_customKeybindsMenuItem is not null &&
            e.PropertyName is nameof(MainViewModel.IsShortcutsEnabled) or null)
        {
            _customKeybindsMenuItem.IsChecked = _mainViewModel.IsShortcutsEnabled;
        }
    }

    private void OnTrayProfilesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        RebuildProfileMenuItems();

    private void RebuildProfileMenuItems()
    {
        _profilesSubmenu.Items.Clear();
        foreach (ProfileMenuItemViewModel profile in _mainViewModel.TrayProfileItems)
        {
            _profilesSubmenu.Items.Add(new NativeMenuItem(profile.Name)
            {
                ToggleType = MenuItemToggleType.Radio,
                IsChecked = profile.IsActive,
                Command = profile.SelectCommand,
            });
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _mainViewModel.PropertyChanged -= OnMainViewModelPropertyChanged;
        _mainViewModel.DeviceDiagnostics.PropertyChanged -= OnDeviceDiagnosticsPropertyChanged;
        _mainViewModel.TrayProfileItems.CollectionChanged -= OnTrayProfilesCollectionChanged;
        _trayIcon.Clicked -= OnTrayIconClicked;
        TrayIcon.SetIcons(_application, []);
        _trayIcon.Dispose();
    }
}
