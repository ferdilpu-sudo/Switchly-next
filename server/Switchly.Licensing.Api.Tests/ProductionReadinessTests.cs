using Switchly.Licensing.Api.Billing;
using Switchly.Licensing.Api.Production;

namespace Switchly.Licensing.Api.Tests;

public sealed class ProductionReadinessTests
{
    [Fact]
    public void CommerceReady_RequiresLiveMidtransConfiguration()
    {
        var options = CreateReadyOptions();

        Assert.True(ProductionReadiness.IsCommerceReady(options));
    }

    [Fact]
    public void CommerceReady_RejectsDisabledOrSandboxConfiguration()
    {
        var disabled = CreateReadyOptions();
        disabled.Enabled = false;

        var sandbox = CreateReadyOptions();
        sandbox.UseProduction = false;

        Assert.False(ProductionReadiness.IsCommerceReady(disabled));
        Assert.False(ProductionReadiness.IsCommerceReady(sandbox));
    }

    [Theory]
    [InlineData("http://switchly.site", "https://api.switchly.site/v1/billing/webhooks/midtrans")]
    [InlineData("https://switchly.site", "http://api.switchly.site/v1/billing/webhooks/midtrans")]
    public void CommerceReady_RequiresHttpsCallbacks(
        string finishUrl,
        string notificationUrl)
    {
        var options = CreateReadyOptions();
        options.FinishUrl = finishUrl;
        options.NotificationUrl = notificationUrl;

        Assert.False(ProductionReadiness.IsCommerceReady(options));
    }

    private static MidtransOptions CreateReadyOptions() => new()
    {
        Enabled = true,
        UseProduction = true,
        ServerKey = "production-server-key",
        FinishUrl = "https://switchly.site",
        NotificationUrl =
            "https://api.switchly.site/v1/billing/webhooks/midtrans"
    };
}
