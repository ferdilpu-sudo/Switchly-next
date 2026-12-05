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

    private void ApplySurfaceVisibilityState()
    {
        try
        {
            if (!_disposed && _browser.IsBrowserInitialized)
            {
                var host = _browser.GetBrowserHost();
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
        }
        catch
        {
        }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindowAsync(IntPtr hWnd, int nCmdShow);

    public bool CanGoBack => _browser.CanGoBack;

    public bool CanGoForward => _browser.CanGoForward;

    public bool IsLoading => _browser.IsLoading;

    public string? Address => _browser.Address;

    public string? Title => _browser.Title;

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
        if (_disposed || !BrowserUrlPolicy.IsAllowedNavigationUrl(url))
        {
            return;
        }

        _browser.Load(url);
    }

    public void GoBack()
    {
        if (!_disposed && _browser.IsBrowserInitialized && _browser.CanGoBack)
        {
            _browser.Back();
        }
    }

    public void GoForward()
    {
        if (!_disposed && _browser.IsBrowserInitialized && _browser.CanGoForward)
        {
            _browser.Forward();
        }
    }

    public void Reload()
    {
        if (!_disposed && _browser.IsBrowserInitialized)
        {
            _browser.Reload();
        }
    }

    public void Stop()
    {
        if (!_disposed && _browser.IsBrowserInitialized)
        {
            _browser.Stop();
        }
    }

    public void ZoomIn()
    {
        if (_disposed || !_browser.IsBrowserInitialized)
        {
            return;
        }

        _zoomLevel = Math.Min(MaxZoomLevel, _zoomLevel + ZoomStep);
        _browser.SetZoomLevel(_zoomLevel);
        ZoomPercentChanged?.Invoke(CalculateZoomPercent(_zoomLevel));
    }

    public void ZoomOut()
    {
        if (_disposed || !_browser.IsBrowserInitialized)
        {
            return;
        }

        _zoomLevel = Math.Max(MinZoomLevel, _zoomLevel - ZoomStep);
        _browser.SetZoomLevel(_zoomLevel);
        ZoomPercentChanged?.Invoke(CalculateZoomPercent(_zoomLevel));
    }

    public void ResetZoom()
    {
        if (_disposed || !_browser.IsBrowserInitialized)
        {
            return;
        }

        _zoomLevel = 0.0;
        _browser.SetZoomLevel(_zoomLevel);
        ZoomPercentChanged?.Invoke(100);
    }

    public void Find(string searchText, bool forward, bool matchCase, bool findNext)
    {
        if (_disposed || !_browser.IsBrowserInitialized || string.IsNullOrEmpty(searchText))
        {
            return;
        }

        _browser.Find(searchText, forward, matchCase, findNext);
    }

    public void StopFinding(bool clearSelection)
    {
        if (_disposed || !_browser.IsBrowserInitialized)
        {
            return;
        }

        _browser.StopFinding(clearSelection);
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
        _lifeSpanHandler.CloseAllPopups();
        try
        {
            if (_browser.IsBrowserInitialized)
            {
                _browser.CloseDevTools();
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
