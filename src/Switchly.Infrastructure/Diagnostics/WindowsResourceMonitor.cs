using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Switchly.Application.Diagnostics;
using Switchly.Domain.Diagnostics;

namespace Switchly.Infrastructure.Diagnostics;

/// <summary>
/// Measures real Windows system/commit memory pressure (<c>GlobalMemoryStatusEx</c>) and total working set across
/// the main Switchly process plus all self-hosted CEF subprocesses (<c>Switchly.App</c> / <c>CefSharp.BrowserSubprocess</c>)
/// (TASK-034, REQ-018).
/// </summary>
public sealed class WindowsResourceMonitor : IResourceMonitor
{
    public ResourceSnapshot CaptureSnapshot(int savedProfileCount, int activeProfileCount)
    {
        var appBytes = MeasureWorkingSetBytes();
        var sysLoadPct = ReadSystemMemoryLoadPercent();
        return new ResourceSnapshot(appBytes, sysLoadPct, activeProfileCount, savedProfileCount);
    }

    private static long MeasureWorkingSetBytes()
    {
        long total = 0;
        var seenPids = new HashSet<int>();
        string? currentProcName = null;

        try
        {
            using var current = Process.GetCurrentProcess();
            current.Refresh();
            seenPids.Add(current.Id);
            currentProcName = current.ProcessName;
            total += current.WorkingSet64;
        }
        catch
        {
        }

        // Include all self-hosted CEF child processes (Switchly.App --type=gpu-process/renderer/utility)
        // as well as standalone CefSharp.BrowserSubprocess if running in non-SelfHost dev/test harnesses.
        var candidateNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Switchly.App",
            "CefSharp.BrowserSubprocess",
        };
        if (!string.IsNullOrWhiteSpace(currentProcName))
        {
            candidateNames.Add(currentProcName);
        }
        else if (!string.IsNullOrWhiteSpace(Environment.ProcessPath))
        {
            candidateNames.Add(Path.GetFileNameWithoutExtension(Environment.ProcessPath));
        }

        foreach (var name in candidateNames)
        {
            try
            {
                foreach (var proc in Process.GetProcessesByName(name))
                {
                    try
                    {
                        if (seenPids.Add(proc.Id))
                        {
                            total += proc.WorkingSet64;
                        }
                    }
                    catch
                    {
                    }
                    finally
                    {
                        proc.Dispose();
                    }
                }
            }
            catch
            {
            }
        }

        return total;
    }

    private static int ReadSystemMemoryLoadPercent()
    {
        if (!OperatingSystem.IsWindows())
        {
            return 0;
        }

        var status = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (!GlobalMemoryStatusEx(ref status))
        {
            return 0;
        }

        var physPct = (int)status.dwMemoryLoad;
        if (status.ullTotalPageFile == 0)
        {
            return physPct;
        }

        // Chromium/V8 PartitionAlloc aborts with OutOfMemory when Windows Commit Charge nears TotalPageFile,
        // so report whichever is higher between physical RAM load and commit-limit utilization.
        var usedCommit = status.ullTotalPageFile > status.ullAvailPageFile
            ? status.ullTotalPageFile - status.ullAvailPageFile
            : 0UL;
        var commitPct = (int)Math.Round(usedCommit * 100.0 / status.ullTotalPageFile);
        return Math.Clamp(Math.Max(physPct, commitPct), 0, 100);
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
}
