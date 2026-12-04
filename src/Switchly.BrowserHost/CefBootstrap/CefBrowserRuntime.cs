using System.IO;
using CefSharp;
using CefSharp.Wpf.HwndHost;
using Switchly.Application.Browser;
using Switchly.BrowserHost.BrowserAdapters;

namespace Switchly.BrowserHost.CefBootstrap;

/// <summary>Sole owner of CefSharp WPF runtime initialization, shutdown, and profile context creation (ADR-003, ADR-011).</summary>
public sealed class CefBrowserRuntime : IBrowserRuntime
{
    private const long LowMemoryThresholdBytes = 10L * 1024 * 1024 * 1024; // <= 10 GB physical RAM (includes 8 GB laptops)

    internal static readonly bool IsLowMemoryMachine = DetectLowMemoryMachine();

    private readonly Action<string>? _diagnosticLogger;
    private string? _rootCachePath;
    private bool _initialized;

    public CefBrowserRuntime(Action<string>? diagnosticLogger = null)
    {
        _diagnosticLogger = diagnosticLogger;
    }

    /// <summary>
    /// Runs CefSharp's built-in self-hosted BrowserSubprocess when the host exe is spawned with CEF child arguments
    /// (<c>--type=gpu-process</c>, <c>--type=renderer</c>, <c>--type=utility</c>). Required for self-contained .NET
    /// deployments (MSIX and self-contained Setup/Portable) where CefSharp.BrowserSubprocess.exe conflicts with the
    /// local self-contained hostfxr.dll.
    /// </summary>
    public static bool TryRunBrowserSubprocess(string[] args, out int exitCode)
    {
        exitCode = CefSharp.BrowserSubprocess.SelfHost.Main(args);
        return exitCode >= 0;
    }

    public bool Initialize(string rootCachePath, string? logDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(rootCachePath))
        {
            throw new ArgumentException("RootCachePath is required.", nameof(rootCachePath));
        }

        var fullRoot = Path.GetFullPath(rootCachePath);
        Directory.CreateDirectory(fullRoot);

        var resolvedLogDir = string.IsNullOrWhiteSpace(logDirectory) ? fullRoot : Path.GetFullPath(logDirectory);
        Directory.CreateDirectory(resolvedLogDir);

        CleanupLegacyVerboseCefLog(resolvedLogDir);

        var baseDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var processPath = Environment.ProcessPath;
        var subprocessPath = !string.IsNullOrWhiteSpace(processPath) && File.Exists(processPath)
            ? processPath
            : Path.Combine(baseDir, "Switchly.App.exe");

        var settings = new CefSettings
        {
            RootCachePath = fullRoot,
            BrowserSubprocessPath = subprocessPath,
            LocalesDirPath = Path.Combine(baseDir, "locales"),
            ResourcesDirPath = baseDir,
#if DEBUG
            LogFile = Path.Combine(resolvedLogDir, "cef-runtime.log"),
            LogSeverity = LogSeverity.Error,
#else
            // Disable raw CEF file logging in Release builds to prevent Chrome Runtime VERBOSE1
            // NetworkDelegate URL dumps (ADR-007 privacy) and avoid multi-megabyte disk I/O stalls.
            LogSeverity = LogSeverity.Disable,
#endif
        };

#if DEBUG
        // Local elevated dev sessions would otherwise trigger CEF auto-de-elevation (exit code 38).
        // Never ship do-not-de-elevate in Release builds (rules.md §5).
        settings.CefCommandLineArgs["do-not-de-elevate"] = "1";
#else
        settings.CefCommandLineArgs["log-severity"] = "disable";
#endif

        // Consolidate same-site pages within the same isolated RequestContext and cap runaway renderer subprocess
        // bursts on 8 GB Windows machines (BrowserContext / RequestContext storage isolation remains strictly enforced).
        var rendererLimit = IsLowMemoryMachine ? "6" : "12";
        settings.CefCommandLineArgs["process-per-site"] = "1";
        settings.CefCommandLineArgs["renderer-process-limit"] = rendererLimit;

        const string extraDisabledFeatures =
            "BackForwardCache,Translate,OptimizationHints,OptimizationGuideModelDownloading,SegmentationPlatform,MediaRouter,DialMediaRouteProvider,CalculateNativeWinOcclusion";
        if (settings.CefCommandLineArgs.TryGetValue("disable-features", out var existingDisabled)
            && !string.IsNullOrWhiteSpace(existingDisabled))
        {
            settings.CefCommandLineArgs["disable-features"] = $"{existingDisabled},{extraDisabledFeatures}";
        }
        else
        {
            settings.CefCommandLineArgs["disable-features"] = extraDisabledFeatures;
        }

        // NOTE: Cef.Initialize(settings) disposes the internal unmanaged settings pointer on completion,
        // so never access `settings.*` properties after Cef.Initialize returns.
        _initialized = Cef.Initialize(settings);
        if (_initialized)
        {
            _rootCachePath = fullRoot;
            _diagnosticLogger?.Invoke(
                $"CEF initialized (LowMemoryHost={IsLowMemoryMachine}, RendererLimit={rendererLimit}).");
        }

        return _initialized;
    }

    public void Shutdown()
    {
        if (!_initialized)
        {
            return;
        }

        _initialized = false;
        Cef.Shutdown();
    }

    public IBrowserProfileContext CreateProfileContext(Guid profileId, string storagePath, bool persistSessionCookies = true)
    {
        if (!_initialized || _rootCachePath is null)
        {
            throw new InvalidOperationException("Browser runtime must be initialized before creating profile contexts.");
        }

        return new CefProfileContext(profileId, storagePath, _rootCachePath, persistSessionCookies);
    }

    public IBrowserWindowHost CreateWindowHost(IBrowserProfileContext profileContext, string initialUrl)
    {
        if (profileContext is not CefProfileContext cefContext)
        {
            throw new ArgumentException("Profile context must be created by CefBrowserRuntime.", nameof(profileContext));
        }

        return new CefWpfWindowHost(cefContext, initialUrl, _diagnosticLogger);
    }

    private static bool DetectLowMemoryMachine()
    {
        try
        {
            var totalBytes = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
            return totalBytes is > 0 and <= LowMemoryThresholdBytes;
        }
        catch
        {
            return false;
        }
    }

    private static void CleanupLegacyVerboseCefLog(string logDir)
    {
        try
        {
            var legacyLog = Path.Combine(logDir, "cef-runtime.log");
            if (File.Exists(legacyLog))
            {
                File.Delete(legacyLog);
            }
        }
        catch
        {
            // Best-effort cleanup if file is not locked.
        }
    }
}
