using System.Threading;
using Switchly.BrowserHost.CefBootstrap;

namespace Switchly.App;

/// <summary>
/// Custom entry point that intercepts CEF child subprocess launches (<c>--type=...</c>) on a clean MTA thread
/// (matching native CefSharp.BrowserSubprocess.exe without pre-initializing COM STA / Win32k OLE windows),
/// and starts the WPF UI on a dedicated STA thread for normal application launches.
/// </summary>
public static class Program
{
    public static int Main(string[] args)
    {
        // IMPORTANT: Always invoke TryRunBrowserSubprocess (CefSharp.BrowserSubprocess.SelfHost.Main) even when args is empty.
        // In self-contained .NET 10 builds, SelfHost.Main initializes CefSharp's C++/CLI CefSharp.Core.Runtime loader for the
        // main process and immediately returns -1 when '--type=' is absent; skipping it leaves CefSettings._cefSettings null.
        if (CefBrowserRuntime.TryRunBrowserSubprocess(args, out var exitCode))
        {
            return exitCode;
        }

        var appExitCode = 0;
        Exception? startupException = null;

        var uiThread = new Thread(() =>
        {
            try
            {
                var app = new App();
                app.InitializeComponent();
                appExitCode = app.Run();
            }
            catch (Exception ex)
            {
                startupException = ex;
            }
        });

        uiThread.SetApartmentState(ApartmentState.STA);
        uiThread.Start();
        uiThread.Join();

        if (startupException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(startupException).Throw();
        }

        return appExitCode;
    }
}
