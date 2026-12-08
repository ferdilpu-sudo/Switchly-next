using Switchly.Core.Licensing;
using Switchly.Licensing.Api.Billing;
using Switchly.Licensing.Api.Data;
using static Switchly.Licensing.Api.Tests.BillingTestFactory;

namespace Switchly.Licensing.Api.Tests;

public sealed class BillingServiceTests
{
    [Fact]
    public async Task DuplicateSettlement_GrantsCreatorOnce()
    {
        await using var testDb = await CreateOrderAsync("sw-m-test");
        var service = CreateService(testDb.Context);
        var notification = CreateNotification(
            "trx-1", "sw-m-test", "settlement");

        var first = await service.ApplyNotificationAsync(
            notification, CancellationToken.None);
        var firstEnd = testDb.Context.Subscriptions.Single().CurrentPeriodEnd;
        var second = await service.ApplyNotificationAsync(
            notification, CancellationToken.None);

        Assert.Equal(WebhookApplyResult.Applied, first);
        Assert.Equal(WebhookApplyResult.Duplicate, second);
        Assert.Equal(firstEnd, testDb.Context.Subscriptions.Single().CurrentPeriodEnd);
        Assert.NotNull(testDb.Context.BillingOrders.Single().EntitlementAppliedAt);
    }

    [Fact]
    public async Task CaptureThenSettlement_GrantsCreatorOnce()
    {
        await using var testDb = await CreateOrderAsync("sw-card");
        var service = CreateService(testDb.Context);

        await service.ApplyNotificationAsync(
            CreateNotification("trx-card", "sw-card", "capture"),
            CancellationToken.None);
        var firstEnd = testDb.Context.Subscriptions.Single().CurrentPeriodEnd;

        await service.ApplyNotificationAsync(
            CreateNotification("trx-card", "sw-card", "settlement"),
            CancellationToken.None);

        Assert.Equal(firstEnd, testDb.Context.Subscriptions.Single().CurrentPeriodEnd);
        Assert.Equal(2, testDb.Context.PaymentEvents.Count());
        Assert.Equal("PAID", testDb.Context.BillingOrders.Single().Status);
    }


    [Fact]
    public async Task ConcurrentCaptureAndSettlement_GrantCreatorOnce()
    {
        await using var testDb = await CreateOrderAsync("sw-concurrent");
        var service = CreateService(testDb.Context);

        await Task.WhenAll(
            service.ApplyNotificationAsync(
                CreateNotification(
                    "trx-concurrent",
                    "sw-concurrent",
                    "capture"),
                CancellationToken.None),
            service.ApplyNotificationAsync(
                CreateNotification(
                    "trx-concurrent",
                    "sw-concurrent",
                    "settlement"),
                CancellationToken.None));

        Assert.Equal(
            "PAID",
            testDb.Context.BillingOrders.Single().Status);
        Assert.NotNull(
            testDb.Context.BillingOrders.Single().EntitlementAppliedAt);
        Assert.Single(testDb.Context.Subscriptions);
    }

    [Fact]
    public async Task PaidThenLatePending_DoesNotDowngradeOrder()
    {
        await using var testDb = await CreateOrderAsync("sw-late");
        var service = CreateService(testDb.Context);

        await service.ApplyNotificationAsync(
            CreateNotification("trx-late", "sw-late", "settlement"),
            CancellationToken.None);
        await service.ApplyNotificationAsync(
            CreateNotification(
                "trx-late", "sw-late", "pending", statusCode: "201"),
            CancellationToken.None);

        Assert.Equal("PAID", testDb.Context.BillingOrders.Single().Status);
        Assert.Equal("ACTIVE", testDb.Context.Subscriptions.Single().Status);
    }

    [Fact]
    public async Task PaidThenRefund_MovesSubscriptionToReview()
    {
        await using var testDb = await CreateOrderAsync("sw-refund");
        var service = CreateService(testDb.Context);

        await service.ApplyNotificationAsync(
            CreateNotification("trx-refund", "sw-refund", "settlement"),
            CancellationToken.None);
        await service.ApplyNotificationAsync(
            CreateNotification("trx-refund", "sw-refund", "refund"),
            CancellationToken.None);

        Assert.Equal("REFUND", testDb.Context.BillingOrders.Single().Status);
        Assert.Equal("REVIEW", testDb.Context.Subscriptions.Single().Status);
    }

    [Fact]
    public async Task UnpaidCancelledRenewal_DoesNotRevokeExistingSubscription()
    {
        await using var testDb = await CreateOrderAsync("sw-cancel");
        var order = testDb.Context.BillingOrders.Single();
        testDb.Context.Subscriptions.Add(new SubscriptionEntity
        {
            Id = Guid.NewGuid(),
            UserId = order.UserId,
            Plan = "CREATOR",
            Status = "ACTIVE",
            Provider = "MIDTRANS",
            CurrentPeriodEnd = DateTimeOffset.UtcNow.AddDays(20).ToUnixTimeSeconds(),
            CreatedAt = 1,
            UpdatedAt = 1
        });
        await testDb.Context.SaveChangesAsync();

        await CreateService(testDb.Context).ApplyNotificationAsync(
            CreateNotification("trx-cancel", "sw-cancel", "cancel"),
            CancellationToken.None);

        Assert.Equal("CANCEL", order.Status);
        Assert.Null(order.EntitlementAppliedAt);
        Assert.Equal("ACTIVE", testDb.Context.Subscriptions.Single().Status);
    }

    [Fact]
    public async Task DeletedAccountOrder_DoesNotRecreateSubscription()
    {
        await using var testDb = await CreateOrderAsync("sw-deleted");
        var order = testDb.Context.BillingOrders.Single();
        order.UserId = Guid.Empty;
        await testDb.Context.SaveChangesAsync();

        var result = await CreateService(testDb.Context).ApplyNotificationAsync(
            CreateNotification("trx-deleted", "sw-deleted", "settlement"),
            CancellationToken.None);

        Assert.Equal(WebhookApplyResult.Applied, result);
        Assert.Equal("PAID", order.Status);
        Assert.Null(order.EntitlementAppliedAt);
        Assert.Empty(testDb.Context.Subscriptions);
    }

    [Fact]
    public async Task AmountMismatch_DoesNotActivateCreator()
    {
        await using var testDb = await CreateOrderAsync(
            "sw-a-test", "annual", SwitchlyPlans.CreatorAnnualPriceIdr);

        var result = await CreateService(testDb.Context).ApplyNotificationAsync(
            CreateNotification(
                "trx-2",
                "sw-a-test",
                "settlement",
                grossAmount: "20000.00"),
            CancellationToken.None);

        Assert.Equal(WebhookApplyResult.AmountMismatch, result);
        Assert.Empty(testDb.Context.Subscriptions);
        Assert.Empty(testDb.Context.PaymentEvents);
    }

    [Fact]
    public async Task RevisedPricing_ActivatesMonthlyAnnualAndPermanentCorrectly()
    {
        Assert.Equal(20_000, SwitchlyPlans.CreatorMonthlyPriceIdr);
        Assert.Equal(150_000, SwitchlyPlans.CreatorAnnualPriceIdr);
        Assert.Equal(350_000, SwitchlyPlans.CreatorPermanentPriceIdr);

        await using var annualDb = await CreateOrderAsync(
            "sw-a-150k", "annual", SwitchlyPlans.CreatorAnnualPriceIdr);
        var annualResult = await CreateService(annualDb.Context).ApplyNotificationAsync(
            CreateNotification("trx-a-150k", "sw-a-150k", "settlement", grossAmount: "150000.00"),
            CancellationToken.None);

        Assert.Equal(WebhookApplyResult.Applied, annualResult);
        var annualSub = annualDb.Context.Subscriptions.Single();
        Assert.False(annualSub.IsPermanent);
        Assert.Equal("MIDTRANS", annualSub.Provider);

        await using var permDb = await CreateOrderAsync(
            "sw-p-350k", "permanent", SwitchlyPlans.CreatorPermanentPriceIdr);
        var permResult = await CreateService(permDb.Context).ApplyNotificationAsync(
            CreateNotification("trx-p-350k", "sw-p-350k", "settlement", grossAmount: "350000.00"),
            CancellationToken.None);

        Assert.Equal(WebhookApplyResult.Applied, permResult);
        var permSub = permDb.Context.Subscriptions.Single();
        Assert.True(permSub.IsPermanent);
        Assert.Equal("MIDTRANS_PERMANENT", permSub.Provider);
        Assert.Equal(SubscriptionMutationService.PermanentSentinelUnixSeconds, permSub.CurrentPeriodEnd);
        Assert.Null(permSub.BoundInstallationHash);
    }

    [Fact]
    public async Task ReviewSubscription_DoesNotResurrectOldPeriod_WhenMonthlyOrderArrives()
    {
        await using var testDb = await CreateOrderAsync(
            "sw-m-after-review", "monthly", SwitchlyPlans.CreatorMonthlyPriceIdr);
        var order = testDb.Context.BillingOrders.Single();
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var farFuture = DateTimeOffset.UtcNow.AddYears(1).ToUnixTimeSeconds();

        testDb.Context.Subscriptions.Add(new SubscriptionEntity
        {
            Id = Guid.NewGuid(),
            UserId = order.UserId,
            Plan = "CREATOR",
            Status = "REVIEW",
            Provider = "MIDTRANS",
            IsPermanent = false,
            CurrentPeriodEnd = farFuture,
            CreatedAt = now - 3600,
            UpdatedAt = now - 60,
        });
        await testDb.Context.SaveChangesAsync();

        var mutation = new SubscriptionMutationService(testDb.Context);
        await mutation.ActivateFromOrderAsync(order, now, CancellationToken.None);
        await testDb.Context.SaveChangesAsync();

        var sub = testDb.Context.Subscriptions.Single();
        Assert.Equal("ACTIVE", sub.Status);
        // Must start from now + 1 month, NOT stack onto the charged-back 1-year REVIEW period (BUG-24).
        Assert.True(sub.CurrentPeriodEnd < farFuture - (60L * 86400));
    }

    [Fact]
    public async Task ActivePermanentLicense_IsNotDowngraded_ByNonPermanentOrder()
    {
        await using var testDb = await CreateOrderAsync(
            "sw-m-on-perm", "monthly", SwitchlyPlans.CreatorMonthlyPriceIdr);
        var order = testDb.Context.BillingOrders.Single();
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        testDb.Context.Subscriptions.Add(new SubscriptionEntity
        {
            Id = Guid.NewGuid(),
            UserId = order.UserId,
            Plan = "CREATOR",
            Status = "ACTIVE",
            Provider = "MIDTRANS_PERMANENT",
            IsPermanent = true,
            BoundInstallationHash = "bound-hash-123",
            CurrentPeriodEnd = SubscriptionMutationService.PermanentSentinelUnixSeconds,
            CreatedAt = now - 86400,
            UpdatedAt = now - 86400,
        });
        await testDb.Context.SaveChangesAsync();

        var mutation = new SubscriptionMutationService(testDb.Context);
        await mutation.ActivateFromOrderAsync(order, now, CancellationToken.None);
        await testDb.Context.SaveChangesAsync();

        var sub = testDb.Context.Subscriptions.Single();
        Assert.True(sub.IsPermanent);
        Assert.Equal("bound-hash-123", sub.BoundInstallationHash);
        Assert.Equal(SubscriptionMutationService.PermanentSentinelUnixSeconds, sub.CurrentPeriodEnd);
    }
}
