using Switchly.Licensing.Api.Accounts;
using Switchly.Licensing.Api.Data;
using Switchly.Licensing.Api.Security;

namespace Switchly.Licensing.Api.Tests;

public sealed class AccountDeletionServiceTests
{
    [Fact]
    public async Task Delete_RemovesIdentityAndDetachesBillingRecords()
    {
        await using var testDb = await TestDatabase.CreateAsync();
        var userId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        testDb.Context.Users.Add(new UserAccountEntity
        {
            Id = userId,
            Email = "person@example.com",
            NormalizedEmail = "PERSON@EXAMPLE.COM",
            CreatedAt = now,
            UpdatedAt = now
        });
        testDb.Context.AuthChallenges.Add(new AuthChallengeEntity
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            CodeHash = new string('A', 64),
            ExpiresAt = now + 600,
            CreatedAt = now
        });
        testDb.Context.AuthSessions.Add(new AuthSessionEntity
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            TokenHash = new string('B', 64),
            ExpiresAt = now + 3600,
            CreatedAt = now
        });
        testDb.Context.Subscriptions.Add(new SubscriptionEntity
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Plan = "CREATOR",
            Status = "ACTIVE",
            Provider = "MIDTRANS",
            CurrentPeriodEnd = now + 3600,
            CreatedAt = now,
            UpdatedAt = now
        });
        testDb.Context.DeviceActivations.Add(new DeviceActivationEntity
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            InstallationHash = new string('C', 64),
            DeviceName = "Test PC",
            IsActive = true,
            CreatedAt = now,
            LastSeenAt = now
        });
        testDb.Context.BillingOrders.Add(new BillingOrderEntity
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ProviderOrderId = "sw-m-delete-test",
            Cadence = "monthly",
            AmountIdr = 35000,
            Status = "PAID",
            ProviderTransactionId = "trx-delete-test",
            CreatedAt = now,
            UpdatedAt = now
        });
        await testDb.Context.SaveChangesAsync();

        var service = new AccountDeletionService(
            testDb.Context,
            new KeyedOperationGate<Guid>());

        var deleted = await service.DeleteAsync(
            userId,
            CancellationToken.None);

        Assert.True(deleted);
        Assert.Empty(testDb.Context.Users);
        Assert.Empty(testDb.Context.AuthChallenges);
        Assert.Empty(testDb.Context.AuthSessions);
        Assert.Empty(testDb.Context.Subscriptions);
        Assert.Empty(testDb.Context.DeviceActivations);
        Assert.Equal(
            Guid.Empty,
            testDb.Context.BillingOrders.Single().UserId);
    }
}
