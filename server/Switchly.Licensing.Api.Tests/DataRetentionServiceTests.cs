using Switchly.Licensing.Api.Data;
using Switchly.Licensing.Api.Retention;

namespace Switchly.Licensing.Api.Tests;

public sealed class DataRetentionServiceTests
{
    [Fact]
    public async Task Purge_RemovesExpiredOperationalRecords()
    {
        await using var testDb = await TestDatabase.CreateAsync();
        var userId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;

        testDb.Context.Users.Add(new UserAccountEntity
        {
            Id = userId,
            Email = "retention@example.com",
            NormalizedEmail = "RETENTION@EXAMPLE.COM",
            CreatedAt = now.ToUnixTimeSeconds(),
            UpdatedAt = now.ToUnixTimeSeconds()
        });
        testDb.Context.AuthChallenges.AddRange(
            Challenge(userId, now.AddDays(-2)),
            Challenge(userId, now));
        testDb.Context.AuthSessions.AddRange(
            Session(userId, now.AddDays(-40)),
            Session(userId, now.AddDays(10)));
        testDb.Context.DeviceActivations.AddRange(
            Device(userId, now.AddDays(-100)),
            Device(userId, now.AddDays(-10)));
        testDb.Context.BillingOrders.AddRange(
            Order(userId, "sw-old", now.AddYears(-11)),
            Order(userId, "sw-new", now.AddDays(-5)));
        testDb.Context.PaymentEvents.AddRange(
            PaymentEvent("old-event", "sw-old", now.AddYears(-11)),
            PaymentEvent("new-event", "sw-new", now.AddDays(-5)));
        await testDb.Context.SaveChangesAsync();

        var result = await new DataRetentionService(
            testDb.Context).PurgeAsync(CancellationToken.None);

        Assert.Equal(1, result.AuthChallengesDeleted);
        Assert.Equal(1, result.AuthSessionsDeleted);
        Assert.Equal(1, result.DeviceActivationsDeleted);
        Assert.Equal(1, result.PaymentEventsDeleted);
        Assert.Equal(1, result.BillingOrdersDeleted);

        Assert.Single(testDb.Context.AuthChallenges);
        Assert.Single(testDb.Context.AuthSessions);
        Assert.Single(testDb.Context.DeviceActivations);
        Assert.Single(testDb.Context.PaymentEvents);
        Assert.Single(testDb.Context.BillingOrders);
        Assert.Single(testDb.Context.Users);
    }

    private static AuthChallengeEntity Challenge(
        Guid userId,
        DateTimeOffset expiresAt) => new()
    {
        Id = Guid.NewGuid(),
        UserId = userId,
        CodeHash = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"),
        ExpiresAt = expiresAt.ToUnixTimeSeconds(),
        CreatedAt = expiresAt.AddMinutes(-10).ToUnixTimeSeconds()
    };

    private static AuthSessionEntity Session(
        Guid userId,
        DateTimeOffset expiresAt) => new()
    {
        Id = Guid.NewGuid(),
        UserId = userId,
        TokenHash = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"),
        ExpiresAt = expiresAt.ToUnixTimeSeconds(),
        CreatedAt = expiresAt.AddDays(-30).ToUnixTimeSeconds()
    };

    private static DeviceActivationEntity Device(
        Guid userId,
        DateTimeOffset deactivatedAt) => new()
    {
        Id = Guid.NewGuid(),
        UserId = userId,
        InstallationHash = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"),
        DeviceName = "Retention PC",
        IsActive = false,
        CreatedAt = deactivatedAt.AddDays(-1).ToUnixTimeSeconds(),
        LastSeenAt = deactivatedAt.ToUnixTimeSeconds(),
        DeactivatedAt = deactivatedAt.ToUnixTimeSeconds()
    };

    private static BillingOrderEntity Order(
        Guid userId,
        string orderId,
        DateTimeOffset createdAt) => new()
    {
        Id = Guid.NewGuid(),
        UserId = userId,
        ProviderOrderId = orderId,
        Cadence = "monthly",
        AmountIdr = 35000,
        Status = "PAID",
        CreatedAt = createdAt.ToUnixTimeSeconds(),
        UpdatedAt = createdAt.ToUnixTimeSeconds()
    };

    private static PaymentEventEntity PaymentEvent(
        string eventId,
        string orderId,
        DateTimeOffset createdAt) => new()
    {
        Id = Guid.NewGuid(),
        Provider = "MIDTRANS",
        ProviderEventId = eventId,
        ProviderOrderId = orderId,
        TransactionStatus = "settlement",
        CreatedAt = createdAt.ToUnixTimeSeconds()
    };
}
