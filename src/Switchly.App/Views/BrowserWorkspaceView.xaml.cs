using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Switchly.App.Common;
using Switchly.App.ViewModels;
using Switchly.Application.Browser;
using Switchly.Application.Vault;
using Switchly.BrowserHost.BrowserAdapters;
using Switchly.Domain.Browser;
using Switchly.Domain.Profiles;

namespace Switchly.App.Views;

/// <summary>
/// Reusable multi-tab isolated browser surface bound to one ProfileId.
/// Hosted either docked inside MainWindow (Hybrid Workspace) or popped out inside BrowserWindow.
/// </summary>
public partial class BrowserWorkspaceView : UserControl
{
    private readonly BrowserProfile _profile;
    private readonly Func<Guid, string?, Task<IWpfBrowserWindowHost>> _createTabHostCallback;
    private readonly Action<Guid, IBrowserWindowHost> _closeTabHostCallback;
    private readonly Func<BrowserProfile, Task> _openNewWindowCallback;
    private readonly Func<Guid, string, Task> _onUrlVisitedCallback;
    private readonly Action<BrowserWorkspaceView> _onAllTabsClosedCallback;
    private readonly Action? _onBackToDashboardCallback;
    private readonly ObservableCollection<BrowserTabItemViewModel> _tabs = [];
    private readonly ObservableCollection<DownloadItemViewModel> _recentDownloads = [];
    private readonly Stack<string> _recentlyClosedUrls = new();

    private readonly DispatcherTimer _toastTimer;
    private BrowserTabItemViewModel? _activeTab;
    private Window? _ownerWindow;
    private DateTimeOffset _downloadPopupClosedUtc;
    private DateTimeOffset _autofillPopupClosedUtc;
    private string? _hoverStatusMessage;
    private bool _isToastVisible;
    private bool _isWorkspaceVisible = true;
    private bool _isFullscreen;
    private bool _disposed;

    public BrowserWorkspaceView(
        BrowserProfile profile,
        IWpfBrowserWindowHost initialHost,
        string initialUrl,
        Func<Guid, string?, Task<IWpfBrowserWindowHost>> createTabHostCallback,
        Action<Guid, IBrowserWindowHost> closeTabHostCallback,
        Func<BrowserProfile, Task> openNewWindowCallback,
        Func<Guid, string, Task> onUrlVisitedCallback,
        Action<BrowserWorkspaceView> onAllTabsClosedCallback,
        Action? onBackToDashboardCallback = null,
        Guid? workspaceGroupId = null,
        string? workspaceGroupName = null)
    {
        InitializeComponent();

        _profile = profile;
        WorkspaceGroupId = workspaceGroupId;
        WorkspaceGroupName = workspaceGroupName;
        _createTabHostCallback = createTabHostCallback;
        _closeTabHostCallback = closeTabHostCallback;
        _openNewWindowCallback = openNewWindowCallback;
        _onUrlVisitedCallback = onUrlVisitedCallback;
        _onAllTabsClosedCallback = onAllTabsClosedCallback;
        _onBackToDashboardCallback = onBackToDashboardCallback;

        ProfileInitialText.Text = string.IsNullOrWhiteSpace(profile.Name)
            ? "P"
            : profile.Name.Trim()[0].ToString().ToUpperInvariant();
        ProfileNameText.Text = string.IsNullOrWhiteSpace(workspaceGroupName)
            ? profile.Name
            : $"{workspaceGroupName}  •  {profile.Name}";
        ApplyBadgeColor(profile.ColorHex);
        // 2-Row Browser Chrome: when docked inside MainWindow, show the sidebar toggle & interactive profile menu pill
        // right inside TabStripBar so MainWindow does not need a separate 3rd chrome bar on top.
        var isDocked = onBackToDashboardCallback is not null;
        BrowserSidebarToggleButton.Visibility = isDocked ? Visibility.Visible : Visibility.Collapsed;
        ProfileMenuChevron.Visibility = isDocked ? Visibility.Visible : Visibility.Collapsed;
        TabStrip.ItemsSource = _tabs;
        DownloadFlyoutList.ItemsSource = _recentDownloads;

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.2) };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            _isToastVisible = false;
            ToastPopup.IsOpen = false;
        };

        DownloadFlyoutPopup.CustomPopupPlacementCallback = PlaceRightAlignedFlyout;
        AutofillFlyoutPopup.CustomPopupPlacementCallback = PlaceRightAlignedFlyout;
        ToastPopup.CustomPopupPlacementCallback = PlaceTopRightInBrowserContainer;

        Loaded += OnWorkspaceLoaded;
        Unloaded += OnWorkspaceUnloaded;
        IsVisibleChanged += (_, _) => SyncPopupVisibility();

        AttachTab(initialHost, initialUrl);
    }

    private void OnWorkspaceLoaded(object sender, RoutedEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        AttachOwnerWindow(Window.GetWindow(this));
        SyncPopupVisibility();
    }

    private void OnWorkspaceUnloaded(object sender, RoutedEventArgs e)
    {
        AttachOwnerWindow(null);
        CloseAllPopups();
    }

    private void AttachOwnerWindow(Window? window)
    {
        if (ReferenceEquals(_ownerWindow, window))
        {
            return;
        }

        if (_ownerWindow is not null)
        {
            _ownerWindow.Activated -= OnOwnerWindowActivated;
            _ownerWindow.Deactivated -= OnOwnerWindowDeactivated;
            _ownerWindow.LocationChanged -= OnOwnerWindowMovedOrResized;
            _ownerWindow.SizeChanged -= OnOwnerWindowSizeChanged;
            _ownerWindow.StateChanged -= OnOwnerWindowStateChanged;
        }

        _ownerWindow = window;

        if (_ownerWindow is not null)
        {
            _ownerWindow.Activated += OnOwnerWindowActivated;
            _ownerWindow.Deactivated += OnOwnerWindowDeactivated;
            _ownerWindow.LocationChanged += OnOwnerWindowMovedOrResized;
            _ownerWindow.SizeChanged += OnOwnerWindowSizeChanged;
            _ownerWindow.StateChanged += OnOwnerWindowStateChanged;
        }
    }

    private void OnOwnerWindowActivated(object? sender, EventArgs e)
        => SyncPopupVisibility();

    private void OnOwnerWindowDeactivated(object? sender, EventArgs e)
        => CloseAllPopups();

    private void OnOwnerWindowMovedOrResized(object? sender, EventArgs e)
    {
        DownloadFlyoutPopup.IsOpen = false;
        AutofillFlyoutPopup.IsOpen = false;
        NudgeNonFocusedPopups();
    }

    private void OnOwnerWindowSizeChanged(object sender, SizeChangedEventArgs e)
    {
        DownloadFlyoutPopup.IsOpen = false;
        AutofillFlyoutPopup.IsOpen = false;
        NudgeNonFocusedPopups();
    }

    private void OnOwnerWindowStateChanged(object? sender, EventArgs e)
    {
        if (_ownerWindow?.WindowState == WindowState.Minimized)
        {
            CloseAllPopups();
        }
        else
        {
            NudgeNonFocusedPopups();
        }
    }

    private void NudgeNonFocusedPopups()
    {
        NudgePopup(InitialLoadingPopup);
        NudgePopup(HoverStatusPopup);
        NudgePopup(ToastPopup);
    }

    private static void NudgePopup(Popup popup)
    {
        if (!popup.IsOpen)
        {
            return;
        }

        var originalOffset = popup.HorizontalOffset;
        popup.HorizontalOffset = originalOffset + 0.1;
        popup.HorizontalOffset = originalOffset;
    }

    private void CloseAllPopups()
    {
        InitialLoadingPopup.IsOpen = false;
        HoverStatusPopup.IsOpen = false;
        DownloadFlyoutPopup.IsOpen = false;
        AutofillFlyoutPopup.IsOpen = false;
        ToastPopup.IsOpen = false;
    }

    private bool CanShowOverlayPopups
        => !_disposed
        && _isWorkspaceVisible
        && IsVisible
        && !_isFullscreen
        && (_ownerWindow is null || (_ownerWindow.IsActive && _ownerWindow.WindowState != WindowState.Minimized));

    private void SyncPopupVisibility()
    {
        if (!CanShowOverlayPopups)
        {
            CloseAllPopups();
            return;
        }

        UpdateNavigationButtons();

        HoverStatusPopup.IsOpen = !string.IsNullOrWhiteSpace(_hoverStatusMessage);
        if (_isToastVisible)
        {
            ToastPopup.IsOpen = true;
        }
    }

    private CustomPopupPlacement[] PlaceRightAlignedFlyout(Size popupSize, Size targetSize, Point offset)
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        var shadowMarginX = 18.0 * dpi.DpiScaleX;
        var gapY = 2.0 * dpi.DpiScaleY;
        var x = targetSize.Width - popupSize.Width + shadowMarginX;
        var y = targetSize.Height + gapY;
        return [new CustomPopupPlacement(new Point(x, y), PopupPrimaryAxis.Horizontal)];
    }

    private CustomPopupPlacement[] PlaceTopRightInBrowserContainer(Size popupSize, Size targetSize, Point offset)
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        var topOffset = 8.0 * dpi.DpiScaleY;
        var x = Math.Max(0, targetSize.Width - popupSize.Width);
        return [new CustomPopupPlacement(new Point(x, topOffset), PopupPrimaryAxis.Horizontal)];
    }

    public Guid ProfileId => _profile.ProfileId;

    public string ProfileName => _profile.Name;

    public string ProfileColorHex => string.IsNullOrWhiteSpace(_profile.ColorHex) ? "#3B82F6" : _profile.ColorHex;

    public Guid? WorkspaceGroupId { get; }

    public string? WorkspaceGroupName { get; }

    public Guid WindowId { get; } = Guid.NewGuid();

    public bool IsDisposed => _disposed;

    public event Action<string>? ActiveTitleChanged;

    public event Action<bool>? FullscreenModeChanged;

    public void SetWorkspaceVisible(bool isVisible)
    {
        if (_disposed || _isWorkspaceVisible == isVisible)
        {
            return;
        }

        _isWorkspaceVisible = isVisible;
        foreach (var tab in _tabs)
        {
            tab.Host.SetSurfaceActive(isVisible && tab == _activeTab);
        }

        SyncPopupVisibility();
    }

    public IReadOnlyList<TabSnapshotInput> CaptureOpenTabs()
        => _tabs.Select(t => new TabSnapshotInput(t.Address, t.Title)).ToList();

    public Task AddRestoredTabAsync(string url) => OpenTabAsync(url, selectTab: false);

    /// <summary>
    /// Focuses an existing tab matching the target URL's host if one is already open,
    /// otherwise opens a new tab directly to <paramref name="targetUrl"/> (D10).
    /// </summary>
    public async Task FocusOrOpenUrlAsync(string targetUrl)
    {
        if (string.IsNullOrWhiteSpace(targetUrl))
        {
            return;
        }

        var targetHost = ExtractNormalizedHost(targetUrl);
        if (!string.IsNullOrEmpty(targetHost))
        {
            var existing = _tabs.FirstOrDefault(t =>
                string.Equals(ExtractNormalizedHost(t.Address), targetHost, StringComparison.OrdinalIgnoreCase));
            if (existing is not null)
            {
                TabStrip.SelectedItem = existing;
                return;
            }
        }

        await OpenTabAsync(targetUrl);
    }

    private static string? ExtractNormalizedHost(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || string.IsNullOrWhiteSpace(uri.Host))
        {
            return null;
        }

        return uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase)
            ? uri.Host[4..]
            : uri.Host;
    }

    public void DisposeAllTabs()
    {
        if (_disposed)
        {
            return;
        }

        if (_isFullscreen)
        {
            SetFullscreenMode(false);
        }

        _toastTimer.Stop();
        _isToastVisible = false;
        _hoverStatusMessage = null;
        CloseAllPopups();
        AttachOwnerWindow(null);
        BrowserContainer.Children.Clear();
        _activeTab = null;
        _disposed = true;
        foreach (var tab in _tabs.ToList())
        {
            tab.IsClosed = true;
            _closeTabHostCallback(_profile.ProfileId, tab.Host);
        }

        _tabs.Clear();
    }

    private void AttachTab(IWpfBrowserWindowHost host, string initialUrl, bool selectTab = true)
    {
        var tab = new BrowserTabItemViewModel(host, initialUrl);

        host.AddressChanged += address => OnTabAddressChanged(tab, address);
        host.TitleChanged += title => Dispatcher.BeginInvoke(() =>
        {
            if (_disposed || tab.IsClosed)
            {
                return;
            }

            tab.Title = title;
            _ = UpdateVisitTitleAsync(tab.Address, title);
            if (_activeTab == tab)
            {
                ActiveTitleChanged?.Invoke($"{tab.Title} — {_profile.Name} | Switchly");
                UpdateNavigationButtons();
            }
        });
        host.LoadingStateChanged += isLoading => Dispatcher.BeginInvoke(() =>
        {
            if (_disposed || tab.IsClosed)
            {
                return;
            }

            tab.IsLoading = isLoading;
            if (isLoading && tab.HasCrashed)
            {
                tab.HasCrashed = false;
                tab.CrashReason = null;
                if (_activeTab == tab)
                {
                    SyncCrashBanner();
                }
            }

            if (_activeTab == tab)
            {
                UpdateNavigationButtons();
            }
        });
        host.NewTabRequested += url => Dispatcher.BeginInvoke(async () =>
        {
            if (!_disposed && !tab.IsClosed)
            {
                await OpenTabAsync(url);
            }
        });
        host.DownloadUpdated += evt =>
        {
            if (!_disposed && !tab.IsClosed)
            {
                _ = HandleDownloadUpdateAsync(evt);
            }
        };
        host.RendererCrashed += reason => Dispatcher.BeginInvoke(() =>
        {
            if (_disposed || tab.IsClosed || !_tabs.Contains(tab))
            {
                return;
            }

            // Never auto-reload a tab on crash (preserves in-progress prompts/work and follows native browser Aw, Snap! recovery).
            tab.HasCrashed = true;
            tab.CrashReason = reason;
            if (_activeTab == tab)
            {
                SyncCrashBanner();
            }
        });
        host.ShortcutPressed += cmd => Dispatcher.BeginInvoke(async () =>
        {
            if (!_disposed && !tab.IsClosed && _activeTab == tab)
            {
                await ExecuteShortcutAsync(cmd);
            }
        });
        host.StatusMessageChanged += message => Dispatcher.BeginInvoke(() =>
        {
            if (_disposed || tab.IsClosed || _activeTab != tab)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(message))
            {
                _hoverStatusMessage = null;
                HoverStatusPopup.IsOpen = false;
            }
            else
            {
                _hoverStatusMessage = message;
                HoverStatusText.Text = message;
                HoverStatusPopup.IsOpen = CanShowOverlayPopups;
            }
        });
        host.ZoomPercentChanged += percent => Dispatcher.BeginInvoke(() =>
        {
            if (_disposed || tab.IsClosed)
            {
                return;
            }

            tab.ZoomPercent = percent;
            if (_activeTab != tab)
            {
                return;
            }

            ZoomBadgeButton.Content = $"{percent}%";
            ZoomBadgeButton.Visibility = percent == 100 ? Visibility.Collapsed : Visibility.Visible;
        });
        host.FullscreenModeChanged += isFullscreen => Dispatcher.BeginInvoke(() =>
        {
            if (_disposed || tab.IsClosed || _activeTab != tab)
            {
                return;
            }

            SetFullscreenMode(isFullscreen);
        });

        host.Control.Visibility = Visibility.Collapsed;
        BrowserContainer.Children.Add(host.Control);
        _tabs.Add(tab);

        if (selectTab || _tabs.Count == 1)
        {
            TabStrip.SelectedItem = tab;
        }
        else
        {
            host.SetSurfaceActive(false);
        }
    }

    private void SetFullscreenMode(bool isFullscreen)
    {
        if (_isFullscreen == isFullscreen)
        {
            return;
        }

        _isFullscreen = isFullscreen;
        var chromeVisibility = isFullscreen ? Visibility.Collapsed : Visibility.Visible;
        ProfileColorStripe.Visibility = chromeVisibility;
        TabStripBar.Visibility = chromeVisibility;
        NavigationToolbarBar.Visibility = chromeVisibility;
        LoadingProgressStrip.Visibility = chromeVisibility;
        if (isFullscreen)
        {
            FindBar.Visibility = Visibility.Collapsed;
            _hoverStatusMessage = null;
            CloseAllPopups();
        }
        else
        {
            SyncPopupVisibility();
        }

        FullscreenModeChanged?.Invoke(isFullscreen);
    }

    private async Task OpenTabAsync(string? url = null, bool selectTab = true)
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            var resolvedUrl = string.IsNullOrWhiteSpace(url) ? "about:blank" : url;
            var host = await _createTabHostCallback(_profile.ProfileId, resolvedUrl);
            if (_disposed)
            {
                _closeTabHostCallback(_profile.ProfileId, host);
                return;
            }

            AttachTab(host, resolvedUrl, selectTab);
        }
        catch (Exception ex)
        {
            if (!_disposed)
            {
                MessageBox.Show($"Gagal membuka tab baru: {ex.Message}", "Switchly", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }

    private void CloseTab(BrowserTabItemViewModel tab)
    {
        var index = _tabs.IndexOf(tab);
        if (index < 0)
        {
            return;
        }

        tab.IsClosed = true;

        if (!string.IsNullOrWhiteSpace(tab.Address) && !string.Equals(tab.Address, "about:blank", StringComparison.OrdinalIgnoreCase))
        {
            _recentlyClosedUrls.Push(tab.Address);
        }

        BrowserContainer.Children.Remove(tab.Host.Control);

        if (ReferenceEquals(_activeTab, tab))
        {
            _activeTab = null;
        }

        _tabs.RemoveAt(index);
        _closeTabHostCallback(_profile.ProfileId, tab.Host);

        if (_tabs.Count == 0)
        {
            _onAllTabsClosedCallback(this);
            return;
        }

        var nextIndex = Math.Min(index, _tabs.Count - 1);
        TabStrip.SelectedItem = _tabs[nextIndex];
    }

    private void OnTabSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_disposed || TabStrip.SelectedItem is not BrowserTabItemViewModel selected || selected.IsClosed)
        {
            return;
        }

        if (_isFullscreen && _activeTab != selected)
        {
            SetFullscreenMode(false);
        }

        if (_activeTab is not null && _activeTab != selected)
        {
            if (FindBar.Visibility == Visibility.Visible)
            {
                _activeTab.Host.StopFinding(clearSelection: true);
            }

            _activeTab.Host.Control.Visibility = Visibility.Collapsed;
            _activeTab.Host.SetSurfaceActive(false);
        }

        _activeTab = selected;
        selected.Host.Control.Visibility = Visibility.Visible;
        selected.Host.SetSurfaceActive(_isWorkspaceVisible);
        AddressBox.Text = selected.Address;
        ZoomBadgeButton.Content = $"{selected.ZoomPercent}%";
        ZoomBadgeButton.Visibility = selected.ZoomPercent == 100 ? Visibility.Collapsed : Visibility.Visible;
        UpdateSecurityIcon(selected.Address);
        _hoverStatusMessage = null;
        HoverStatusPopup.IsOpen = false;
        DownloadFlyoutPopup.IsOpen = false;
        AutofillFlyoutPopup.IsOpen = false;

        SyncCrashBanner();
        ActiveTitleChanged?.Invoke($"{selected.Title} — {_profile.Name} | Switchly");
        UpdateNavigationButtons();
    }

    private void SyncCrashBanner()
    {
        if (_activeTab is { HasCrashed: true } crashed)
        {
            var reason = string.IsNullOrWhiteSpace(crashed.CrashReason)
                ? "Proses renderer berhenti merespons."
                : crashed.CrashReason;
            CrashRecoveryMessageText.Text = $"{reason} Profil lain tetap aman. Klik Muat Ulang Tab untuk memulihkan.";
            CrashRecoveryBanner.Visibility = Visibility.Visible;
        }
        else
        {
            CrashRecoveryBanner.Visibility = Visibility.Collapsed;
        }
    }

    private void RecoverOrReloadTab(BrowserTabItemViewModel? tab)
    {
        if (tab is null)
        {
            return;
        }

        tab.HasCrashed = false;
        tab.CrashReason = null;
        if (_activeTab == tab)
        {
            SyncCrashBanner();
        }

        if (string.IsNullOrWhiteSpace(tab.Host.Address) &&
            !string.IsNullOrWhiteSpace(tab.Address) &&
            !string.Equals(tab.Address, "about:blank", StringComparison.OrdinalIgnoreCase))
        {
            tab.Host.Navigate(tab.Address);
        }
        else
        {
            tab.Host.Reload();
        }
    }

    private void OnTabAddressChanged(BrowserTabItemViewModel tab, string address)
    {
        if (_disposed || tab.IsClosed)
        {
            return;
        }

        Dispatcher.BeginInvoke(() =>
        {
            if (_disposed || tab.IsClosed)
            {
                return;
            }

            tab.Address = address;
            if (_activeTab == tab)
            {
                if (!AddressBox.IsKeyboardFocusWithin)
                {
                    AddressBox.Text = address;
                }

                UpdateSecurityIcon(address);
                UpdateNavigationButtons();
            }

            _ = RecordVisitAsync(address, tab.Title);
        });

        if (!string.IsNullOrWhiteSpace(address) &&
            (address.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
             address.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
        {
            _ = _onUrlVisitedCallback(_profile.ProfileId, address);
        }
    }

    private void UpdateSecurityIcon(string? address)
    {
        var isHttps = !string.IsNullOrWhiteSpace(address)
            && address.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

        var iconKey = isHttps ? "IconLock" : "IconGlobe";
        if (System.Windows.Application.Current?.TryFindResource(iconKey) is Geometry geometry)
        {
            SecurityIconPath.Data = geometry;
        }

        var brushKey = isHttps ? "SuccessTextBrush" : "TextMutedBrush";
        SecurityIconPath.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, brushKey);

        SecurityIconPath.ToolTip = isHttps
            ? "Koneksi aman (HTTPS)"
            : "Halaman lokal / non-HTTPS";
    }

    private void ShowToast(string message)
    {
        ToastText.Text = message;
        _isToastVisible = true;
        ToastPopup.IsOpen = CanShowOverlayPopups;
        if (ToastPopup.IsOpen)
        {
            NudgePopup(ToastPopup);
        }

        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private async Task RecordVisitAsync(string address, string title)
    {
        if (string.IsNullOrWhiteSpace(address) ||
            address.StartsWith("about:", StringComparison.OrdinalIgnoreCase) ||
            address.StartsWith("chrome:", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            using var scope = App.Services.CreateScope();
            var history = scope.ServiceProvider.GetRequiredService<IHistoryService>();
            await history.RecordVisitAsync(_profile.ProfileId, address, title);
        }
        catch
        {
        }
    }

    private async Task UpdateVisitTitleAsync(string address, string title)
    {
        if (string.IsNullOrWhiteSpace(address) ||
            string.IsNullOrWhiteSpace(title) ||
            address.StartsWith("about:", StringComparison.OrdinalIgnoreCase) ||
            address.StartsWith("chrome:", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            using var scope = App.Services.CreateScope();
            var history = scope.ServiceProvider.GetRequiredService<IHistoryService>();
            await history.UpdateTitleAsync(_profile.ProfileId, address, title);
        }
        catch
        {
        }
    }

    private void UpdateNavigationButtons()
    {
        BackButton.IsEnabled = _activeTab?.Host.CanGoBack ?? false;
        ForwardButton.IsEnabled = _activeTab?.Host.CanGoForward ?? false;

        var isLoading = _activeTab?.IsLoading ?? false;
        LoadingProgressBar.Visibility = isLoading ? Visibility.Visible : Visibility.Collapsed;
        var isInitialBlankLoad = isLoading &&
            (string.IsNullOrWhiteSpace(_activeTab?.Title) ||
             string.Equals(_activeTab?.Title, "Tab Baru", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(_activeTab?.Title, "about:blank", StringComparison.OrdinalIgnoreCase));
        InitialLoadingPopup.IsOpen = CanShowOverlayPopups && isInitialBlankLoad;
        var iconKey = isLoading ? "IconClose" : "IconRefresh";
        if (System.Windows.Application.Current?.TryFindResource(iconKey) is Geometry geometry)
        {
            ReloadIconPath.Data = geometry;
        }
    }

    private void ApplyBadgeColor(string? colorHex)
    {
        var effectiveHex = string.IsNullOrWhiteSpace(colorHex) ? "#2563EB" : colorHex;
        try
        {
            if (ColorConverter.ConvertFromString(effectiveHex) is Color color)
            {
                var solid = new SolidColorBrush(color);
                solid.Freeze();
                ProfileColorStripe.Background = solid;
                ProfileBadge.Background = solid;
                var softTint = new SolidColorBrush(Color.FromArgb(0x24, color.R, color.G, color.B));
                softTint.Freeze();
                var borderTint = new SolidColorBrush(Color.FromArgb(0x88, color.R, color.G, color.B));
                borderTint.Freeze();
                ProfileBadgeButton.Background = softTint;
                ProfileBadgeButton.BorderBrush = borderTint;
            }
        }
        catch
        {
        }
    }

    private void OnToggleHostSidebarClick(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is MainWindow main)
        {
            main.ToggleSidebarFromBrowser();
        }
    }

    private void OnProfileBadgeMenuClick(object sender, RoutedEventArgs e)
    {
        if (_onBackToDashboardCallback is null || Window.GetWindow(this) is not MainWindow main)
        {
            return;
        }

        var menu = new ContextMenu();
        var running = main.GetRunningWorkspaces();
        if (running.Count > 0)
        {
            foreach (var ws in running)
            {
                var item = new MenuItem
                {
                    Header = ws.IsCurrent ? $"✓  {ws.DisplayTitle}" : $"    {ws.DisplayTitle}",
                    FontWeight = ws.IsCurrent ? FontWeights.SemiBold : FontWeights.Normal,
                };
                var captured = ws;
                item.Click += (_, _) => main.ActivateRunningWorkspace(captured);
                menu.Items.Add(item);
            }

            menu.Items.Add(new Separator());
        }

        var switcherItem = new MenuItem { Header = "Pindah Profil Cepat (Ctrl+Shift+K)" };
        switcherItem.Click += (_, _) => main.OpenProfileSwitcher();
        menu.Items.Add(switcherItem);

        var allProfilesItem = new MenuItem { Header = "Daftar Semua Profil" };
        allProfilesItem.Click += (_, _) => _onBackToDashboardCallback.Invoke();
        menu.Items.Add(allProfilesItem);

        var newWinItem = new MenuItem { Header = "Buka Profil Ini di Jendela Baru" };
        newWinItem.Click += async (_, _) => await _openNewWindowCallback(_profile);
        menu.Items.Add(newWinItem);

        menu.Items.Add(new Separator());

        var closeSessionItem = new MenuItem
        {
            Header = $"Tutup Sesi '{_profile.Name}'",
            FontWeight = FontWeights.SemiBold,
        };
        closeSessionItem.SetResourceReference(Control.ForegroundProperty, "DangerSoftTextBrush");
        closeSessionItem.Click += async (_, _) => await main.CloseSingleProfileSessionAsync(_profile.ProfileId);
        menu.Items.Add(closeSessionItem);

        menu.PlacementTarget = ProfileBadgeButton;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void OnBrowserMoreMenuClick(object sender, RoutedEventArgs e)
    {
        if (BrowserMoreButton.ContextMenu is not null)
        {
            BrowserMoreButton.ContextMenu.PlacementTarget = BrowserMoreButton;
            BrowserMoreButton.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            BrowserMoreButton.ContextMenu.IsOpen = true;
        }
    }

    private void OnManageBookmarksMenuClick(object sender, RoutedEventArgs e)
        => OpenLibraryDialog(ProfileLibraryTab.Bookmarks);

    private void OnBackToDashboardClick(object sender, RoutedEventArgs e)
        => _onBackToDashboardCallback?.Invoke();

    private void OnBackClick(object sender, RoutedEventArgs e) => _activeTab?.Host.GoBack();

    private void OnForwardClick(object sender, RoutedEventArgs e) => _activeTab?.Host.GoForward();

    private void OnReloadClick(object sender, RoutedEventArgs e)
    {
        if (_activeTab is null)
        {
            return;
        }

        if (_activeTab.IsLoading)
        {
            _activeTab.Host.Stop();
        }
        else
        {
            RecoverOrReloadTab(_activeTab);
        }
    }

    private async void OnNewTabClick(object sender, RoutedEventArgs e) => await OpenTabAsync();

    private void OnTabItemMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Middle && sender is FrameworkElement { Tag: BrowserTabItemViewModel tab })
        {
            e.Handled = true;
            CloseTab(tab);
        }
    }

    private void OnCloseTabClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: BrowserTabItemViewModel tab })
        {
            CloseTab(tab);
        }
    }

    private void OnTabReloadContextClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: BrowserTabItemViewModel tab })
        {
            tab.Host.Reload();
        }
    }

    private async void OnTabDuplicateContextClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: BrowserTabItemViewModel tab })
        {
            await OpenTabAsync(tab.Address);
        }
    }

    private void OnTabCopyUrlContextClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: BrowserTabItemViewModel tab } && !string.IsNullOrWhiteSpace(tab.Address))
        {
            try
            {
                Clipboard.SetText(tab.Address);
                ShowToast("URL tab disalin ke clipboard");
            }
            catch
            {
            }
        }
    }

    private void OnCloseOtherTabsContextClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: BrowserTabItemViewModel keepTab })
        {
            var others = _tabs.Where(t => t != keepTab).ToList();
            foreach (var other in others)
            {
                CloseTab(other);
            }

            TabStrip.SelectedItem = keepTab;
        }
    }

    private async void OnReopenClosedTabContextClick(object sender, RoutedEventArgs e)
    {
        if (_recentlyClosedUrls.Count > 0)
        {
            await OpenTabAsync(_recentlyClosedUrls.Pop());
        }
        else
        {
            ShowToast("Tidak ada tab tertutup yang bisa dibuka kembali");
        }
    }

    private void OnAddressPasteAndGoClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (Clipboard.ContainsText())
            {
                AddressBox.Text = Clipboard.GetText().Trim();
                NavigateToAddressBox();
            }
        }
        catch
        {
        }
    }

    private void OnNavigateClick(object sender, RoutedEventArgs e) => NavigateToAddressBox();

    private void OnAddressBoxGotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        AddressBox.SelectAll();
    }

    private void OnAddressBoxPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!AddressBox.IsKeyboardFocusWithin)
        {
            e.Handled = true;
            AddressBox.Focus();
            AddressBox.SelectAll();
        }
    }

    private void OnAddressBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            NavigateToAddressBox();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            AddressBox.Text = _activeTab?.Address ?? string.Empty;
            Keyboard.ClearFocus();
            e.Handled = true;
        }
    }

    private async void OnNewWindowClick(object sender, RoutedEventArgs e)
        => await _openNewWindowCallback(_profile);

    private async void OnClearProfileCacheMenuClick(object sender, RoutedEventArgs e)
        => await ProfileCacheUiHelper.ConfirmAndClearAsync(Window.GetWindow(this), _profile, reopenIfActive: true);

    private void OnBookmarkRightClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        OpenLibraryDialog(ProfileLibraryTab.Bookmarks);
    }

    private async void OnBookmarkMenuClick(object sender, RoutedEventArgs e)
    {
        if (_activeTab is null || string.IsNullOrWhiteSpace(_activeTab.Address)
            || _activeTab.Address.StartsWith("about:", StringComparison.OrdinalIgnoreCase))
        {
            OpenLibraryDialog(ProfileLibraryTab.Bookmarks);
            return;
        }

        try
        {
            using var scope = App.Services.CreateScope();
            var bookmarks = scope.ServiceProvider.GetRequiredService<IBookmarkService>();
            await bookmarks.AddBookmarkAsync(_profile.ProfileId, _activeTab.Title, _activeTab.Address);
            ShowToast($"Bookmark disimpan di profil {_profile.Name} (klik kanan untuk kelola)");
        }
        catch (Exception ex)
        {
            ShowToast($"Gagal menyimpan bookmark: {ex.Message}");
        }
    }

    private void OnResetZoomClick(object sender, RoutedEventArgs e) => _activeTab?.Host.ResetZoom();

    private void OnFindToggleClick(object sender, RoutedEventArgs e)
    {
        if (FindBar.Visibility == Visibility.Visible)
        {
            CloseFindBar();
        }
        else
        {
            OpenFindBar();
        }
    }

    private void OpenFindBar()
    {
        FindBar.Visibility = Visibility.Visible;
        FindBox.Focus();
        FindBox.SelectAll();
    }

    private void CloseFindBar()
    {
        FindBar.Visibility = Visibility.Collapsed;
        _activeTab?.Host.StopFinding(clearSelection: true);
    }

    private void OnCloseFindClick(object sender, RoutedEventArgs e) => CloseFindBar();

    private void OnFindNextClick(object sender, RoutedEventArgs e)
        => _activeTab?.Host.Find(FindBox.Text, forward: true, matchCase: false, findNext: true);

    private void OnFindPreviousClick(object sender, RoutedEventArgs e)
        => _activeTab?.Host.Find(FindBox.Text, forward: false, matchCase: false, findNext: true);

    private void OnFindBoxTextChanged(object sender, TextChangedEventArgs e)
    {
        var query = FindBox.Text;
        if (string.IsNullOrEmpty(query))
        {
            _activeTab?.Host.StopFinding(clearSelection: true);
        }
        else
        {
            _activeTab?.Host.Find(query, forward: true, matchCase: false, findNext: false);
        }
    }

    private void OnFindBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CloseFindBar();
        }
        else if (e.Key == Key.Enter)
        {
            e.Handled = true;
            var forward = (Keyboard.Modifiers & ModifierKeys.Shift) == 0;
            _activeTab?.Host.Find(FindBox.Text, forward: forward, matchCase: false, findNext: true);
        }
    }

    private void OnShowHistoryClick(object sender, RoutedEventArgs e)
        => OpenLibraryDialog(ProfileLibraryTab.History);

    private async void OnShowDownloadsClick(object sender, RoutedEventArgs e)
    {
        if (DownloadFlyoutPopup.IsOpen)
        {
            DownloadFlyoutPopup.IsOpen = false;
            return;
        }

        if ((DateTimeOffset.UtcNow - _downloadPopupClosedUtc).TotalMilliseconds < 250)
        {
            return;
        }

        AutofillFlyoutPopup.IsOpen = false;
        await LoadRecentDownloadsAsync();
        if (_disposed || !IsLoaded || !CanShowOverlayPopups)
        {
            return;
        }

        DownloadFlyoutPopup.IsOpen = true;
    }

    private void OnCloseDownloadFlyoutClick(object sender, RoutedEventArgs e)
        => DownloadFlyoutPopup.IsOpen = false;

    private void OnDownloadFlyoutPopupClosed(object? sender, EventArgs e)
        => _downloadPopupClosedUtc = DateTimeOffset.UtcNow;

    private void OnOpenFullDownloadsClick(object sender, RoutedEventArgs e)
    {
        DownloadFlyoutPopup.IsOpen = false;
        OpenLibraryDialog(ProfileLibraryTab.Downloads);
    }

    private void OnFlyoutOpenFileClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: DownloadItemViewModel item })
        {
            DownloadItemViewModel.OpenDownloadedFile(item.TargetPath);
        }
    }

    private void OnFlyoutShowInFolderClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: DownloadItemViewModel item })
        {
            DownloadItemViewModel.ShowInExplorer(item.TargetPath);
        }
    }

    private async Task LoadRecentDownloadsAsync()
    {
        try
        {
            using var scope = App.Services.CreateScope();
            var downloads = scope.ServiceProvider.GetRequiredService<IDownloadService>();
            var records = await downloads.ListByProfileAsync(_profile.ProfileId, limit: 8);

            _recentDownloads.Clear();
            foreach (var record in records)
            {
                _recentDownloads.Add(DownloadItemViewModel.FromRecord(record));
            }

            UpdateDownloadIndicators();
        }
        catch
        {
        }
    }

    private void UpdateDownloadIndicators()
    {
        DownloadFlyoutEmptyText.Visibility = _recentDownloads.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        DownloadActiveDot.Visibility = _recentDownloads.Any(d => d.IsInProgress) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OpenLibraryDialog(ProfileLibraryTab initialTab)
    {
        var owner = Window.GetWindow(this);
        var dialog = new ProfileLibraryDialog(
            _profile.ProfileId,
            _profile.Name,
            initialTab,
            url => _activeTab?.Host.Navigate(url))
        {
            Owner = owner,
        };
        dialog.ShowDialog();
    }

    private async void OnAutofillPasswordClick(object sender, RoutedEventArgs e)
    {
        if (AutofillFlyoutPopup.IsOpen)
        {
            AutofillFlyoutPopup.IsOpen = false;
            return;
        }

        if ((DateTimeOffset.UtcNow - _autofillPopupClosedUtc).TotalMilliseconds < 250)
        {
            return;
        }

        DownloadFlyoutPopup.IsOpen = false;
        AutofillFeedbackText.Visibility = Visibility.Collapsed;

        var currentUrl = _activeTab?.Address;
        var hostLabel = ExtractNormalizedHost(currentUrl);
        AutofillSiteSubtitle.Text = string.IsNullOrEmpty(hostLabel)
            ? $"Profil aktif: {_profile.Name}"
            : $"Situs: {hostLabel}  •  Profil: {_profile.Name}";

        try
        {
            using var scope = App.Services.CreateScope();
            var vault = scope.ServiceProvider.GetRequiredService<IPasswordVaultService>();
            var matches = string.IsNullOrWhiteSpace(currentUrl)
                ? []
                : await vault.FindMatchesForUrlAsync(_profile.ProfileId, currentUrl);

            if (_disposed || !IsLoaded || !CanShowOverlayPopups)
            {
                return;
            }

            AutofillMatchesList.ItemsSource = matches;
            AutofillMatchesList.Visibility = matches.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            AutofillEmptyHint.Visibility = matches.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            AutofillEmptyHint.Text = string.IsNullOrEmpty(hostLabel)
                ? $"Buka halaman login terlebih dahulu, atau kelola sandi untuk profil '{_profile.Name}'."
                : $"Belum ada sandi tersimpan untuk {hostLabel} pada profil '{_profile.Name}'.";
            AutofillFlyoutPopup.IsOpen = true;
        }
        catch (Exception ex)
        {
            if (_disposed || !IsLoaded || !CanShowOverlayPopups)
            {
                return;
            }

            AutofillMatchesList.Visibility = Visibility.Collapsed;
            AutofillEmptyHint.Visibility = Visibility.Collapsed;
            AutofillFeedbackText.Text = $"Gagal membaca Password Vault: {ex.Message}";
            AutofillFeedbackText.Visibility = Visibility.Visible;
            AutofillFlyoutPopup.IsOpen = true;
        }
    }

    private async void OnAutofillMatchItemClick(object sender, RoutedEventArgs e)
    {
        if (_activeTab is null || sender is not FrameworkElement { Tag: VaultCredentialMatch selected })
        {
            return;
        }

        try
        {
            var filled = await _activeTab.Host.FillLoginFormAsync(selected.Username, selected.Password, selected.Origin);
            if (filled)
            {
                AutofillFlyoutPopup.IsOpen = false;
                ShowToast($"Sandi {selected.Username} berhasil diisikan");
            }
            else
            {
                AutofillFeedbackText.Text = "Kolom email/sandi belum terlihat di halaman ini. Buka formulir login situs lalu klik ulang.";
                AutofillFeedbackText.Visibility = Visibility.Visible;
            }
        }
        catch (Exception ex)
        {
            AutofillFeedbackText.Text = $"Gagal mengisi formulir: {ex.Message}";
            AutofillFeedbackText.Visibility = Visibility.Visible;
        }
    }

    private void OnAutofillAddCredentialClick(object sender, RoutedEventArgs e)
    {
        AutofillFlyoutPopup.IsOpen = false;
        string? prefillOrigin = null;
        if (!string.IsNullOrWhiteSpace(_activeTab?.Address) &&
            Uri.TryCreate(_activeTab.Address, UriKind.Absolute, out var uri) &&
            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            prefillOrigin = $"{uri.Scheme}://{uri.Authority}";
        }

        var dlg = new SecurityAndBackupDialog(
            initialTabIndex: 2,
            initialProfileId: _profile.ProfileId,
            prefillOrigin: prefillOrigin)
        {
            Owner = Window.GetWindow(this),
        };
        dlg.ShowDialog();
    }

    private void OnAutofillImportCsvClick(object sender, RoutedEventArgs e)
    {
        AutofillFlyoutPopup.IsOpen = false;
        var dlg = new SecurityAndBackupDialog(
            initialTabIndex: 2,
            initialProfileId: _profile.ProfileId)
        {
            Owner = Window.GetWindow(this),
        };
        dlg.ShowDialog();
    }

    private void OnCloseAutofillFlyoutClick(object sender, RoutedEventArgs e)
        => AutofillFlyoutPopup.IsOpen = false;

    private void OnAutofillFlyoutPopupClosed(object? sender, EventArgs e)
        => _autofillPopupClosedUtc = DateTimeOffset.UtcNow;

    private void OnFlyoutPopupPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && sender is Popup popup)
        {
            popup.IsOpen = false;
            e.Handled = true;
        }
    }

    private async Task HandleDownloadUpdateAsync(DownloadUpdateEvent evt)
    {
        await RecordDownloadUpdateAsync(evt);

        _ = Dispatcher.BeginInvoke(() =>
        {
            if (_disposed)
            {
                return;
            }

            var existing = _recentDownloads.FirstOrDefault(d =>
                string.Equals(d.TargetPath, evt.TargetPath, StringComparison.OrdinalIgnoreCase));

            var wasCompleted = existing?.IsCompleted == true;
            if (existing is not null)
            {
                existing.ApplyUpdate(evt);
            }
            else
            {
                _recentDownloads.Insert(0, DownloadItemViewModel.FromEvent(evt));
                while (_recentDownloads.Count > 8)
                {
                    _recentDownloads.RemoveAt(_recentDownloads.Count - 1);
                }
            }

            UpdateDownloadIndicators();

            if (evt.State == Domain.Downloads.DownloadState.Completed && !wasCompleted)
            {
                ShowToast($"Unduhan selesai: {evt.SuggestedFileName}");
            }
        });
    }

    private static async Task RecordDownloadUpdateAsync(DownloadUpdateEvent evt)
    {
        try
        {
            using var scope = App.Services.CreateScope();
            var downloads = scope.ServiceProvider.GetRequiredService<IDownloadService>();
            await downloads.RecordOrUpdateAsync(evt);
        }
        catch
        {
        }
    }

    private void OnRecoverCrashedTabClick(object sender, RoutedEventArgs e)
        => RecoverOrReloadTab(_activeTab);

    private async Task ExecuteShortcutAsync(BrowserShortcutCommand command)
    {
        switch (command)
        {
            case BrowserShortcutCommand.NewTab:
                await OpenTabAsync();
                break;
            case BrowserShortcutCommand.CloseTab when _activeTab is not null:
                CloseTab(_activeTab);
                break;
            case BrowserShortcutCommand.ReopenClosedTab when _recentlyClosedUrls.Count > 0:
                await OpenTabAsync(_recentlyClosedUrls.Pop());
                break;
            case BrowserShortcutCommand.FocusAddressBar:
                AddressBox.Focus();
                AddressBox.SelectAll();
                break;
            case BrowserShortcutCommand.Reload:
                RecoverOrReloadTab(_activeTab);
                break;
            case BrowserShortcutCommand.NextTab when _tabs.Count > 1 && _activeTab is not null:
                var next = (_tabs.IndexOf(_activeTab) + 1) % _tabs.Count;
                TabStrip.SelectedItem = _tabs[next];
                break;
            case BrowserShortcutCommand.PreviousTab when _tabs.Count > 1 && _activeTab is not null:
                var prev = (_tabs.IndexOf(_activeTab) - 1 + _tabs.Count) % _tabs.Count;
                TabStrip.SelectedItem = _tabs[prev];
                break;
            case BrowserShortcutCommand.ZoomIn:
                _activeTab?.Host.ZoomIn();
                break;
            case BrowserShortcutCommand.ZoomOut:
                _activeTab?.Host.ZoomOut();
                break;
            case BrowserShortcutCommand.ResetZoom:
                _activeTab?.Host.ResetZoom();
                break;
            case BrowserShortcutCommand.FindInPage:
                OpenFindBar();
                break;
            case BrowserShortcutCommand.ToggleSidebar:
                if (Window.GetWindow(this) is MainWindow mainForSidebar)
                {
                    mainForSidebar.ToggleSidebarFromBrowser();
                }
                break;
            case BrowserShortcutCommand.QuickSearch:
                var targetMain = Window.GetWindow(this) as MainWindow
                    ?? System.Windows.Application.Current?.MainWindow as MainWindow;
                if (targetMain is not null)
                {
                    targetMain.Activate();
                    targetMain.OpenProfileSwitcher();
                }
                break;
        }
    }

    private async void OnWorkspacePreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (_isFullscreen)
            {
                SetFullscreenMode(false);
                e.Handled = true;
                return;
            }
            if (AutofillFlyoutPopup.IsOpen)
            {
                AutofillFlyoutPopup.IsOpen = false;
                e.Handled = true;
                return;
            }
            if (DownloadFlyoutPopup.IsOpen)
            {
                DownloadFlyoutPopup.IsOpen = false;
                e.Handled = true;
                return;
            }

            if (FindBar.Visibility == Visibility.Visible)
            {
                CloseFindBar();
                e.Handled = true;
                return;
            }
        }

        if (e.Key == Key.F5)
        {
            e.Handled = true;
            await ExecuteShortcutAsync(BrowserShortcutCommand.Reload);
            return;
        }

        if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.T)
        {
            if (_recentlyClosedUrls.Count > 0)
            {
                e.Handled = true;
                await ExecuteShortcutAsync(BrowserShortcutCommand.ReopenClosedTab);
            }

            return;
        }

        if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.Tab)
        {
            if (_tabs.Count > 1 && _activeTab is not null)
            {
                e.Handled = true;
                await ExecuteShortcutAsync(BrowserShortcutCommand.PreviousTab);
            }

            return;
        }

        if (Keyboard.Modifiers != ModifierKeys.Control)
        {
            return;
        }

        BrowserShortcutCommand? cmd = e.Key switch
        {
            Key.T => BrowserShortcutCommand.NewTab,
            Key.W when _activeTab is not null => BrowserShortcutCommand.CloseTab,
            Key.L => BrowserShortcutCommand.FocusAddressBar,
            Key.F => BrowserShortcutCommand.FindInPage,
            Key.R => BrowserShortcutCommand.Reload,
            Key.Tab when _tabs.Count > 1 && _activeTab is not null => BrowserShortcutCommand.NextTab,
            Key.OemPlus or Key.Add => BrowserShortcutCommand.ZoomIn,
            Key.OemMinus or Key.Subtract => BrowserShortcutCommand.ZoomOut,
            Key.D0 or Key.NumPad0 => BrowserShortcutCommand.ResetZoom,
            _ => null,
        };

        if (cmd is not null)
        {
            e.Handled = true;
            await ExecuteShortcutAsync(cmd.Value);
        }
    }

    private void NavigateToAddressBox()
    {
        if (_activeTab is null)
        {
            return;
        }

        var resolvedUrl = BrowserUrlPolicy.ResolveAddressBarInput(AddressBox.Text);
        if (resolvedUrl is null)
        {
            MessageBox.Show(
                "Skema URL ini diblokir demi keamanan. Hanya http://, https://, dan about:blank yang diizinkan.",
                "Switchly",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            AddressBox.Text = _activeTab.Address;
            return;
        }

        _activeTab.Host.Navigate(resolvedUrl);
    }
}
