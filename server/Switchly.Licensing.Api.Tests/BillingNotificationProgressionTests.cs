using Switchly.Licensing.Api.Billing;
using static Switchly.Licensing.Api.Tests.BillingTestFactory;

namespace Switchly.Licensing.Api.Tests;

public sealed class BillingNotificationProgressionTests
{
    [Fact]
    public async Task ChallengedCaptureThenAcceptedCapture_GrantsCreatorOnce()
    {
        await using var testDb = await CreateOrderAsync("sw-card-review");
        var service = CreateService(testDb.Context);

        var challenged = await service.ApplyNotificationAsync(
            CreateNotification(
                "trx-card-review",
                "sw-card-review",
                "capture",
                fraudStatus: "challenge"),
            CancellationToken.None);

        Assert.Equal(WebhookApplyResult.Applied, challenged);
        Assert.Empty(testDb.Context.Subscriptions);
        Assert.Equal("CAPTURE", testDb.Context.BillingOrders.Single().Status);

        var accepted = await service.ApplyNotificationAsync(
            CreateNotification(
                "trx-card-review",
                "sw-card-review",
                "capture",
                fraudStatus: "accept"),
            CancellationToken.None);

        Assert.Equal(WebhookApplyResult.Applied, accepted);
        Assert.Single(testDb.Context.Subscriptions);
        Assert.Equal("ACTIVE", testDb.Context.Subscriptions.Single().Status);
        Assert.Equal("PAID", testDb.Context.BillingOrders.Single().Status);
        Assert.NotNull(testDb.Context.BillingOrders.Single().EntitlementAppliedAt);
        Assert.Single(testDb.Context.PaymentEvents);

        var duplicate = await service.ApplyNotificationAsync(
            CreateNotification(
                "trx-card-review",
                "sw-card-review",
                "capture",
                fraudStatus: "accept"),
            CancellationToken.None);

        Assert.Equal(WebhookApplyResult.Duplicate, duplicate);
        Assert.Single(testDb.Context.Subscriptions);
    }
}
