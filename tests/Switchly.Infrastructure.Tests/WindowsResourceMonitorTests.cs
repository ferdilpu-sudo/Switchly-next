using Switchly.Infrastructure.Diagnostics;

namespace Switchly.Infrastructure.Tests;

public sealed class WindowsResourceMonitorTests
{
    [Fact]
    public void CaptureSnapshot_ReportsPositiveWorkingSetAndValidMemoryLoadPercent()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var monitor = new WindowsResourceMonitor();
        var snapshot = monitor.CaptureSnapshot(savedProfileCount: 10, activeProfileCount: 1);

        Assert.True(snapshot.AppWorkingSetBytes > 5 * 1024 * 1024);
        Assert.InRange(snapshot.SystemMemoryLoadPercent, 1, 100);
        Assert.Equal(10, snapshot.SavedProfileCount);
        Assert.Equal(1, snapshot.ActiveProfileCount);
    }
}
