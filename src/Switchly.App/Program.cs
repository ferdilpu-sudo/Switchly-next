using Switchly.BrowserHost.CefBootstrap;

namespace Switchly.App;

/// <summary>
/// Custom STA entry point that intercepts CEF child subprocess launches (--type=...)
/// before WPF initializes, enabling reliable self-contained .NET 10 MSIX and Setup builds.
/// </summary>
public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (CefBrowserRuntime.TryRunBrowserSubprocess(args, out var exitCode))
        {
            return exitCode;
        }

        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }
}
