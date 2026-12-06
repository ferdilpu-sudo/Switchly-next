using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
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

        CleanupLegacyCefLogs(resolvedLogDir);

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
            // Disable raw CEF file logging in Release builds because Chrome Runtime emits VERBOSE1 URL
            // dumps whenever a LogFile is open (ADR-007 privacy and disk I/O performance).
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

#if DIAGNOSTIC_CDP
        // Local-only loopback CDP port for chrome-devtools-mcp diagnostics (never compiled into Release packages).
        settings.RemoteDebuggingPort = 9222;
        settings.CefCommandLineArgs["remote-debugging-address"] = "127.0.0.1";
#endif

        // Do not clamp renderer-process-limit and keep CalculateNativeWinOcclusion enabled (default in Chrome/Edge)
        // so background hidden HwndHost tabs freeze animations/timers and release compositor resources natively.
        const string extraDisabledFeatures =
            "BackForwardCache,Translate,OptimizationHints,OptimizationGuideModelDownloading,SegmentationPlatform,MediaRouter,DialMediaRouteProvider";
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
                $"CEF initialized (LowMemoryHost={IsLowMemoryMachine}, NativeHwndHost=True).");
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

        return new CefWpfWindowHost(cefContext, initialUrl, fatalLogPath: null, _diagnosticLogger);
    }

    internal static (string Summary, string? FatalLine) CaptureCrashDiagnostics(string? fatalLogPath, string? errorMessage)
    {
        var sb = new StringBuilder();

        try
        {
            var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            if (GlobalMemoryStatusEx(ref mem))
            {
                var freePhysMb = mem.ullAvailPhys / (1024 * 1024);
                var totalCommitMb = mem.ullTotalPageFile / (1024 * 1024);
                var freeCommitMb = mem.ullAvailPageFile / (1024 * 1024);
                var commitPct = totalCommitMb > 0
                    ? (int)Math.Round((totalCommitMb - freeCommitMb) * 100.0 / totalCommitMb)
                    : 0;
                sb.Append($"OS_MEM(Phys={mem.dwMemoryLoad}%, FreePhysMB={freePhysMb}, Commit={commitPct}%, FreeCommitMB={freeCommitMb})");
            }
        }
        catch
        {
        }

        try
        {
            long wsBytes = 0;
            long privBytes = 0;
            var procCount = 0;
            foreach (var proc in Process.GetProcessesByName("Switchly.App"))
            {
                try
                {
                    procCount++;
                    wsBytes += proc.WorkingSet64;
                    privBytes += proc.PrivateMemorySize64;
                }
                catch
                {
                }
                finally
                {
                    proc.Dispose();
                }
            }

            if (procCount > 0)
            {
                if (sb.Length > 0)
                {
                    sb.Append(' ');
                }

                sb.Append($"APP_MEM(Procs={procCount}, WS_MB={wsBytes / (1024 * 1024)}, PrivateMB={privBytes / (1024 * 1024)})");
            }
        }
        catch
        {
        }

        var redactedMsg = SanitizeDiagnosticSnippet(errorMessage);
        if (!string.IsNullOrEmpty(redactedMsg))
        {
            sb.Append($" CEF_MSG=\"{redactedMsg}\"");
        }

        var fatalLine = ReadRecentFatalLine(fatalLogPath);
        if (!string.IsNullOrEmpty(fatalLine))
        {
            sb.Append($" CEF_FATAL=\"{fatalLine}\"");
        }

        return (sb.ToString(), fatalLine);
    }

    private static string? ReadRecentFatalLine(string? fatalLogPath)
    {
        if (string.IsNullOrWhiteSpace(fatalLogPath) || !File.Exists(fatalLogPath))
        {
            return null;
        }

        try
        {
            var info = new FileInfo(fatalLogPath);
            if ((DateTime.UtcNow - info.LastWriteTimeUtc) > TimeSpan.FromSeconds(30))
            {
                return null;
            }

            using var fs = new FileStream(fatalLogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length > 8192)
            {
                fs.Seek(-8192, SeekOrigin.End);
            }

            using var reader = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            string? lastFatal = null;
            string? lastNonEmpty = null;
            while (reader.ReadLine() is { } line)
            {
                var trimmed = line.Trim();
                if (string.IsNullOrEmpty(trimmed))
                {
                    continue;
                }

                lastNonEmpty = trimmed;
                if (trimmed.Contains("FATAL", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.Contains("out of memory", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.Contains("Check failed", StringComparison.OrdinalIgnoreCase))
                {
                    lastFatal = trimmed;
                }
            }

            return SanitizeDiagnosticSnippet(lastFatal ?? lastNonEmpty);
        }
        catch
        {
            return null;
        }
    }

    private static string? SanitizeDiagnosticSnippet(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var clean = Regex.Replace(raw.Trim(), @"https?://\S+|file:///\S+", "<url>", RegexOptions.IgnoreCase);
        clean = clean.Replace('"', '\'');
        return clean.Length > 300 ? clean[..300] : clean;
    }

    private static void CleanupLegacyCefLogs(string logDir)
    {
        foreach (var fileName in new[] { "cef-runtime.log", "cef-fatal.log" })
        {
            try
            {
                var path = Path.Combine(logDir, fileName);
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch
            {
                // Best-effort cleanup if file is not locked.
            }
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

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
}
