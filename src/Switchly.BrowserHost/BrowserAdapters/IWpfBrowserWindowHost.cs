using System.Windows;
using Switchly.Application.Browser;

namespace Switchly.BrowserHost.BrowserAdapters;

/// <summary>WPF-facing browser host contract exposing the embeddable visual control without leaking CefSharp types.</summary>
public interface IWpfBrowserWindowHost : IBrowserWindowHost
{
    FrameworkElement Control { get; }

    /// <summary>
    /// Adjusts off-screen rendering frame rate based on whether this tab surface is currently visible to the user,
    /// reducing background CPU/GPU bitmap copy overhead when tabs or workspaces are hidden.
    /// </summary>
    void SetSurfaceActive(bool isActive);
}
