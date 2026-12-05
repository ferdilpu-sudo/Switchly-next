using CefSharp;
using CefSharp.Handler;
using Switchly.Domain.Browser;

namespace Switchly.BrowserHost.CefCallbacks;

/// <summary>
/// Enforces navigation URL scheme policy inside CEF (blocking file:, chrome:, data: top-level,
/// and external OS protocol invocations) and observes renderer crashes (TASK-035, REQ-005).
/// </summary>
internal sealed class ProfileRequestHandler : RequestHandler
{
    private readonly Action<string> _onRendererCrashed;
    private readonly Func<CefTerminationStatus, int, string?, string?>? _onDiagnosticLog;

    public ProfileRequestHandler(
        Action<string> onRendererCrashed,
        Func<CefTerminationStatus, int, string?, string?>? onDiagnosticLog = null)
    {
        _onRendererCrashed = onRendererCrashed ?? throw new ArgumentNullException(nameof(onRendererCrashed));
        _onDiagnosticLog = onDiagnosticLog;
    }

    protected override bool OnBeforeBrowse(
        IWebBrowser chromiumWebBrowser,
        IBrowser browser,
        IFrame frame,
        IRequest request,
        bool userGesture,
        bool isRedirect)
    {
        if (request is null)
        {
            return false;
        }

        var url = request.Url?.Trim() ?? string.Empty;
        if (frame is { IsMain: true })
        {
            // Main frame: allow http/https, about:blank, and blob: (block top-level data:, file:, chrome:, custom OS schemes).
            var isAllowedMain = BrowserUrlPolicy.IsAllowedNavigationUrl(url)
                || url.StartsWith("blob:", StringComparison.OrdinalIgnoreCase);

            return !isAllowedMain;
        }

        // Subframe: allow http/https, about:blank/about:srcdoc, blob:, and data: media/frames; block file:, chrome:, devtools:, OS schemes.
        var isAllowedSubframe = BrowserUrlPolicy.IsAllowedDownloadUrl(url)
            || string.Equals(url, "about:srcdoc", StringComparison.OrdinalIgnoreCase);

        return !isAllowedSubframe;
    }

    protected override void OnRenderProcessTerminated(
        IWebBrowser chromiumWebBrowser,
        IBrowser browser,
        CefTerminationStatus status,
        int errorCode,
        string errorMessage)
    {
        var fatalHint = _onDiagnosticLog?.Invoke(status, errorCode, errorMessage);

        // OAuth / secondary popups share the parent RequestHandler; never show a crash banner on the healthy parent tab.
        if (browser is { IsPopup: true })
        {
            return;
        }

        var isHeapOrAllocOom =
            (!string.IsNullOrWhiteSpace(fatalHint) &&
             (fatalHint.Contains("out of memory", StringComparison.OrdinalIgnoreCase) ||
              fatalHint.Contains("heap limit", StringComparison.OrdinalIgnoreCase) ||
              fatalHint.Contains("Allocation failed", StringComparison.OrdinalIgnoreCase))) ||
            (!string.IsNullOrWhiteSpace(errorMessage) &&
             errorMessage.Contains("out of memory", StringComparison.OrdinalIgnoreCase));

        var reason = status switch
        {
            CefTerminationStatus.OutOfMemory => "Tab kehabisan memori sistem (Out of Memory).",
            CefTerminationStatus.ProcessWasKilled => "Proses tab dihentikan oleh sistem karena beban memori.",
            CefTerminationStatus.ProcessCrashed when isHeapOrAllocOom => "Tab kehabisan batas memori per-proses (V8/PartitionAlloc OOM).",
            CefTerminationStatus.ProcessCrashed => $"Proses renderer berhenti tiba-tiba (crash 0x{errorCode:X8}).",
            _ => $"Proses renderer berhenti merespons (0x{errorCode:X8}).",
        };

        _onRendererCrashed(reason);
    }
}
