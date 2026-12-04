using CefSharp;
using CefSharp.Handler;

namespace Switchly.BrowserHost.CefCallbacks;

/// <summary>
/// Forwards CEF address, title, link hover status messages, and HTML5 fullscreen mode transitions to the WPF shell.
/// </summary>
internal sealed class ProfileDisplayHandler : DisplayHandler
{
    private readonly Action<string> _onAddressChanged;
    private readonly Action<string> _onTitleChanged;
    private readonly Action<string> _onStatusMessageChanged;
    private readonly Action<bool> _onFullscreenModeChanged;

    public ProfileDisplayHandler(
        Action<string> onAddressChanged,
        Action<string> onTitleChanged,
        Action<string> onStatusMessageChanged,
        Action<bool> onFullscreenModeChanged)
    {
        _onAddressChanged = onAddressChanged ?? throw new ArgumentNullException(nameof(onAddressChanged));
        _onTitleChanged = onTitleChanged ?? throw new ArgumentNullException(nameof(onTitleChanged));
        _onStatusMessageChanged = onStatusMessageChanged ?? throw new ArgumentNullException(nameof(onStatusMessageChanged));
        _onFullscreenModeChanged = onFullscreenModeChanged ?? throw new ArgumentNullException(nameof(onFullscreenModeChanged));
    }

    protected override void OnAddressChanged(IWebBrowser chromiumWebBrowser, AddressChangedEventArgs addressChangedArgs)
    {
        _onAddressChanged(addressChangedArgs.Address ?? string.Empty);
    }

    protected override void OnTitleChanged(IWebBrowser chromiumWebBrowser, TitleChangedEventArgs titleChangedArgs)
    {
        _onTitleChanged(titleChangedArgs.Title ?? string.Empty);
    }

    protected override void OnStatusMessage(IWebBrowser chromiumWebBrowser, StatusMessageEventArgs statusMessageArgs)
    {
        _onStatusMessageChanged(statusMessageArgs.Value ?? string.Empty);
    }

    protected override void OnFullscreenModeChange(IWebBrowser chromiumWebBrowser, IBrowser browser, bool fullscreen)
    {
        _onFullscreenModeChanged(fullscreen);
    }
}
