using Microsoft.Extensions.Options;
using Switchly.Core.Licensing;
using Switchly.Licensing.Api.Billing;
using Switchly.Licensing.Api.Data;
using Switchly.Licensing.Api.Security;

namespace Switchly.Licensing.Api.Tests;

internal static class BillingTestFactory
{
    internal static async Task<TestDatabase> CreateOrderAsync(
        string orderId,
        string cadence = "monthly",
        int amount = SwitchlyPlans.CreatorMonthlyPriceIdr)
    {
        var testDb = await TestDatabase.CreateAsync();
        testDb.Context.BillingOrders.Add(new BillingOrderEntity
        {
            Id = Guid.NewGuid(),
            UserId = Guid.NewGuid(),
            ProviderOrderId = orderId,
            Cadence = cadence,
            AmountIdr = amount,
            Status = "PENDING",
            CreatedAt = 1,
            UpdatedAt = 1
        });
        await testDb.Context.SaveChangesAsync();
        return testDb;
    }

    internal static MidtransNotification CreateNotification(
        string transactionId,
        string orderId,
        string status,
        string statusCode = "200",
        string grossAmount = "20000.00",
        string? fraudStatus = "accept") => new(
            transactionId,
            orderId,
            grossAmount,
            statusCode,
            "not-used-here",
            status,
            fraudStatus);

    internal static BillingService CreateService(
        LicensingDbContext db) =>
        new(
            db,
            new MidtransClient(
                new HttpClient(),
                Options.Create(new MidtransOptions())),
            new SubscriptionMutationService(db),
            new KeyedOperationGate<string>(),
            new KeyedOperationGate<Guid>());
}
