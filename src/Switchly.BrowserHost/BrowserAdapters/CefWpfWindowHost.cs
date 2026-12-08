using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using CefSharp;
using CefSharp.Wpf.HwndHost;
using Switchly.Application.Browser;
using Switchly.BrowserHost.CefBootstrap;
using Switchly.BrowserHost.CefCallbacks;
using Switchly.Domain.Browser;

namespace Switchly.BrowserHost.BrowserAdapters;

/// <summary>Native Win32 HwndHost ChromiumWebBrowser tab host bound to a single isolated CefProfileContext.</summary>
internal sealed class CefWpfWindowHost : IWpfBrowserWindowHost
{
    private const double ZoomStep = 0.5;
    private const double MinZoomLevel = -3.0;
    private const double MaxZoomLevel = 4.0;
    private const int SwHide = 0;
    private const int SwShowNa = 8;

    private readonly ChromiumWebBrowser _browser;
    private readonly ProfileLifeSpanHandler _lifeSpanHandler;
    private double _zoomLevel;
    private bool _isSurfaceActive = true;
    private bool _disposed;

    public CefWpfWindowHost(
        CefProfileContext profileContext,
        string initialUrl,
        string? fatalLogPath = null,
        Action<string>? diagnosticLogger = null)
    {
        ArgumentNullException.ThrowIfNull(profileContext);

        var safeInitialUrl = BrowserUrlPolicy.IsAllowedNavigationUrl(initialUrl)
            ? initialUrl
            : BrowserUrlPolicy.BlankUrl;

        _lifeSpanHandler = new ProfileLifeSpanHandler(url => NewTabRequested?.Invoke(url));
        _browser = new ChromiumWebBrowser(safeInitialUrl)
        {
            RequestContext = profileContext.RequestContext,
            LifeSpanHandler = _lifeSpanHandler,
            DownloadHandler = new ProfileDownloadHandler(profileContext.ProfileId, evt => DownloadUpdated?.Invoke(evt)),
            RequestHandler = new ProfileRequestHandler(
                reason => RendererCrashed?.Invoke(reason),
                (status, errorCode, errorMessage) =>
                {
                    var (summary, fatalLine) = CefBrowserRuntime.CaptureCrashDiagnostics(fatalLogPath, errorMessage);
                    diagnosticLogger?.Invoke(
                        $"CEF renderer terminated for profile {profileContext.ProfileId:D}: Status={status}, ErrorCode=0x{errorCode:X8}. {summary}");
                    return fatalLine;
                }),
            KeyboardHandler = new ProfileKeyboardHandler(cmd => ShortcutPressed?.Invoke(cmd)),
            DisplayHandler = new ProfileDisplayHandler(
                address => AddressChanged?.Invoke(address),
                title => TitleChanged?.Invoke(title),
                msg => StatusMessageChanged?.Invoke(msg),
                isFullscreen => FullscreenModeChanged?.Invoke(isFullscreen)),
            MenuHandler = new ProfileContextMenuHandler(
                url => NewTabRequested?.Invoke(url),
                text => System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
                {
                    try
                    {
                        Clipboard.SetText(text);
                    }
                    catch
                    {
                    }
                })),
        };

        _browser.LoadingStateChanged += OnBrowserLoadingStateChanged;
        _browser.IsBrowserInitializedChanged += OnBrowserInitializedChanged;
    }

    public FrameworkElement Control => _browser;

    public void SetSurfaceActive(bool isActive)
    {
        if (_disposed)
        {
            return;
        }

        _isSurfaceActive = isActive;
        ApplySurfaceVisibilityState();
    }

    private void OnBrowserInitializedChanged(object? sender, EventArgs e)
    {
        if (!_disposed && _browser.IsBrowserInitialized)
        {
            ApplySurfaceVisibilityState();
        }
    }

    private IBrowser? TryGetLiveBrowser()
    {
        if (_disposed || _browser.IsDisposed)
        {
            return null;
        }

        try
        {
            var browser = _browser.GetBrowser();
            return browser is { IsDisposed: false } ? browser : null;
        }
        catch
        {
            return null;
        }
    }

    private void ApplySurfaceVisibilityState()
    {
        try
        {
            var host = TryGetLiveBrowser()?.GetHost();
            if (host is not null)
            {
                var hwnd = host.GetWindowHandle();
                if (hwnd != IntPtr.Zero)
                {
                    ShowWindowAsync(hwnd, _isSurfaceActive ? SwShowNa : SwHide);
                }

                if (_isSurfaceActive)
                {
                    host.Invalidate(PaintElementType.View);
                }
            }
        }
        catch
        {
        }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindowAsync(IntPtr hWnd, int nCmdShow);

    public bool CanGoBack => !_disposed && !_browser.IsDisposed && (TryGetLiveBrowser()?.CanGoBack ?? false);

    public bool CanGoForward => !_disposed && !_browser.IsDisposed && (TryGetLiveBrowser()?.CanGoForward ?? false);

    public bool IsLoading => !_disposed && !_browser.IsDisposed && (TryGetLiveBrowser()?.IsLoading ?? false);

    public string? Address => _disposed || _browser.IsDisposed ? null : _browser.Address;

    public string? Title => _disposed || _browser.IsDisposed ? null : _browser.Title;

    public event Action<string>? AddressChanged;

    public event Action<string>? TitleChanged;

    public event Action<bool>? LoadingStateChanged;

    public event Action<string>? NewTabRequested;

    public event Action<DownloadUpdateEvent>? DownloadUpdated;

    public event Action<string>? RendererCrashed;

    public event Action<BrowserShortcutCommand>? ShortcutPressed;

    public event Action<string>? StatusMessageChanged;

    public event Action<int>? ZoomPercentChanged;

    public event Action<bool>? FullscreenModeChanged;

    public void Navigate(string url)
    {
        if (_disposed || _browser.IsDisposed || !BrowserUrlPolicy.IsAllowedNavigationUrl(url))
        {
            return;
        }

        if (TryGetLiveBrowser() is { } liveBrowser)
        {
            try
            {
                using var mainFrame = liveBrowser.MainFrame;
                if (mainFrame is { IsDisposed: false })
                {
                    mainFrame.LoadUrl(url);
                    return;
                }

                // After a renderer crash, MainFrame may be null; Reload() revives the renderer process safely.
                liveBrowser.Reload();
                return;
            }
            catch
            {
                return;
            }
        }

        try
        {
            if (!_browser.IsBrowserInitialized)
            {
                _browser.Address = url;
            }
        }
        catch
        {
        }
    }

    public void GoBack()
    {
        try
        {
            if (TryGetLiveBrowser() is { CanGoBack: true } liveBrowser)
            {
                liveBrowser.GoBack();
            }
        }
        catch
        {
        }
    }

    public void GoForward()
    {
        try
        {
            if (TryGetLiveBrowser() is { CanGoForward: true } liveBrowser)
            {
                liveBrowser.GoForward();
            }
        }
        catch
        {
        }
    }

    public void Reload()
    {
        try
        {
            TryGetLiveBrowser()?.Reload();
        }
        catch
        {
        }
    }

    public void Stop()
    {
        try
        {
            TryGetLiveBrowser()?.StopLoad();
        }
        catch
        {
        }
    }

    public void ZoomIn()
    {
        var host = TryGetLiveBrowser()?.GetHost();
        if (host is null)
        {
            return;
        }

        _zoomLevel = Math.Min(MaxZoomLevel, _zoomLevel + ZoomStep);
        try
        {
            host.SetZoomLevel(_zoomLevel);
        }
        catch
        {
            return;
        }

        ZoomPercentChanged?.Invoke(CalculateZoomPercent(_zoomLevel));
    }

    public void ZoomOut()
    {
        var host = TryGetLiveBrowser()?.GetHost();
        if (host is null)
        {
            return;
        }

        _zoomLevel = Math.Max(MinZoomLevel, _zoomLevel - ZoomStep);
        try
        {
            host.SetZoomLevel(_zoomLevel);
        }
        catch
        {
            return;
        }

        ZoomPercentChanged?.Invoke(CalculateZoomPercent(_zoomLevel));
    }

    public void ResetZoom()
    {
        var host = TryGetLiveBrowser()?.GetHost();
        if (host is null)
        {
            return;
        }

        _zoomLevel = 0.0;
        try
        {
            host.SetZoomLevel(_zoomLevel);
        }
        catch
        {
            return;
        }

        ZoomPercentChanged?.Invoke(100);
    }

    public void Find(string searchText, bool forward, bool matchCase, bool findNext)
    {
        if (string.IsNullOrEmpty(searchText))
        {
            return;
        }

        try
        {
            TryGetLiveBrowser()?.GetHost()?.Find(searchText, forward, matchCase, findNext);
        }
        catch
        {
        }
    }

    public void StopFinding(bool clearSelection)
    {
        try
        {
            TryGetLiveBrowser()?.GetHost()?.StopFinding(clearSelection);
        }
        catch
        {
        }
    }

    private static int CalculateZoomPercent(double zoomLevel)
        => (int)Math.Round(Math.Pow(1.2, zoomLevel) * 100.0);

    public async Task<bool> FillLoginFormAsync(string username, string password, string? expectedOrigin = null)
    {
        if (_disposed || !_browser.IsBrowserInitialized)
        {
            return false;
        }

        if (!Switchly.Domain.Vault.VaultOriginNormalizer.TryNormalizeOrigin(expectedOrigin, out var normalizedExpectedOrigin))
        {
            return false;
        }

        var userJson = JsonSerializer.Serialize(username ?? string.Empty);
        var passJson = JsonSerializer.Serialize(password ?? string.Empty);
        var originJson = JsonSerializer.Serialize(normalizedExpectedOrigin);

        // One-shot IIFE with mandatory fail-closed in-page TOCTOU origin check and native HTMLInputElement value setter
        // so React/Vue/Next.js/Angular controlled inputs receive the updated value cleanly.
        var script = $$"""
            (function(u, p, expectedOrigin) {
                var currentOrigin = (window.location && window.location.origin) ? window.location.origin.toLowerCase() : '';
                if (!expectedOrigin || currentOrigin !== expectedOrigin.toLowerCase()) {
                    return false;
                }
                function isVisible(el) {
                    if (!el || el.disabled || el.readOnly) return false;
                    var style = window.getComputedStyle(el);
                    if (style.display === 'none' || style.visibility === 'hidden') return false;
                    var rect = el.getBoundingClientRect();
                    return rect.width > 0 && rect.height > 0;
                }
                function setNativeValue(el, val) {
                    var proto = window.HTMLInputElement && window.HTMLInputElement.prototype;
                    var desc = proto ? Object.getOwnPropertyDescriptor(proto, 'value') : null;
                    if (desc && desc.set) {
                        desc.set.call(el, val);
                    } else {
                        el.value = val;
                    }
                    el.dispatchEvent(new Event('input', { bubbles: true }));
                    el.dispatchEvent(new Event('change', { bubbles: true }));
                }

                var filled = false;
                var allInputs = Array.from(document.querySelectorAll('input')).filter(isVisible);
                var passInput = allInputs.find(function(i) { return (i.type || '').toLowerCase() === 'password'; });

                var userCandidates = allInputs.filter(function(i) {
                    var t = (i.type || 'text').toLowerCase();
                    if (t !== 'email' && t !== 'text' && t !== 'tel') return false;
                    var hint = ((i.name || '') + ' ' + (i.id || '') + ' ' + (i.autocomplete || '') + ' ' + (i.placeholder || '')).toLowerCase();
                    return t === 'email' || /user|email|login|account|identifier|phone/.test(hint) || !!passInput;
                });

                var userInput = null;
                if (passInput && passInput.form) {
                    userInput = userCandidates.find(function(i) { return i.form === passInput.form; }) || null;
                }
                if (!userInput && userCandidates.length > 0) {
                    userInput = userCandidates[0];
                }

                if (userInput && u) {
                    setNativeValue(userInput, u);
                    filled = true;
                }
                if (passInput && p) {
                    setNativeValue(passInput, p);
                    filled = true;
                }
                return filled;
            })({{userJson}}, {{passJson}}, {{originJson}});
            """;

        try
        {
            var response = await _browser.EvaluateScriptAsync(script, timeout: TimeSpan.FromSeconds(5));
            return response.Success && response.Result is bool ok && ok;
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        AddressChanged = null;
        TitleChanged = null;
        LoadingStateChanged = null;
        NewTabRequested = null;
        DownloadUpdated = null;
        RendererCrashed = null;
        ShortcutPressed = null;
        StatusMessageChanged = null;
        ZoomPercentChanged = null;
        FullscreenModeChanged = null;

        _lifeSpanHandler.CloseAllPopups();
        try
        {
            if (!_browser.IsDisposed && _browser.IsBrowserInitialized)
            {
                _browser.GetBrowser()?.GetHost()?.CloseDevTools();
            }
        }
        catch
        {
        }

        _browser.LoadingStateChanged -= OnBrowserLoadingStateChanged;
        _browser.IsBrowserInitializedChanged -= OnBrowserInitializedChanged;
        _browser.Dispose();
    }

    private void OnBrowserLoadingStateChanged(object? sender, LoadingStateChangedEventArgs e)
        => LoadingStateChanged?.Invoke(e.IsLoading);
}
