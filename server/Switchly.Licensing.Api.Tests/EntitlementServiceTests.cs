using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using Switchly.Licensing.Api.Data;
using Switchly.Licensing.Api.Licensing;
using Switchly.Licensing.Api.Security;

namespace Switchly.Licensing.Api.Tests;

public sealed class EntitlementServiceTests
{
    [Fact]
    public async Task ThirdActiveDevice_IsRejected()
    {
        await using var testDb = await TestDatabase.CreateAsync();
        var userId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        testDb.Context.Subscriptions.Add(new SubscriptionEntity
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Plan = "CREATOR",
            Status = "ACTIVE",
            Provider = "MIDTRANS",
            CurrentPeriodEnd = now + (30L * 24 * 60 * 60),
            CreatedAt = now,
            UpdatedAt = now
        });
        await testDb.Context.SaveChangesAsync();

        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var signer = new EntitlementSigner(
            Options.Create(new EntitlementSigningOptions
            {
                PrivateKeyPem = key.ExportECPrivateKeyPem()
            }),
            new TestHostEnvironment());
        var service = new EntitlementService(
            testDb.Context,
            signer,
            new KeyedOperationGate<Guid>());

        Assert.NotNull(await service.ActivateAsync(
            userId,
            new ActivateDeviceRequest(Guid.NewGuid(), "PC 1"),
            CancellationToken.None));
        Assert.NotNull(await service.ActivateAsync(
            userId,
            new ActivateDeviceRequest(Guid.NewGuid(), "PC 2"),
            CancellationToken.None));

        var error = await Assert.ThrowsAsync<DeviceLimitReachedException>(() =>
            service.ActivateAsync(
                userId,
                new ActivateDeviceRequest(Guid.NewGuid(), "PC 3"),
                CancellationToken.None));

        Assert.Equal(2, error.Limit);
        Assert.Equal(2, testDb.Context.DeviceActivations.Count(x => x.IsActive));
    }

    [Fact]
    public async Task DeactivatedSlot_CanBeReused()
    {
        await using var testDb = await TestDatabase.CreateAsync();
        var userId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        testDb.Context.Subscriptions.Add(new SubscriptionEntity
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Plan = "CREATOR",
            Status = "ACTIVE",
            Provider = "MIDTRANS",
            CurrentPeriodEnd = now + (30L * 24 * 60 * 60),
            CreatedAt = now,
            UpdatedAt = now
        });
        await testDb.Context.SaveChangesAsync();

        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var signer = new EntitlementSigner(
            Options.Create(new EntitlementSigningOptions
            {
                PrivateKeyPem = key.ExportECPrivateKeyPem()
            }),
            new TestHostEnvironment());
        var service = new EntitlementService(
            testDb.Context,
            signer,
            new KeyedOperationGate<Guid>());
        var first = Guid.NewGuid();

        await service.ActivateAsync(
            userId,
            new ActivateDeviceRequest(first, "PC 1"),
            CancellationToken.None);
        await service.ActivateAsync(
            userId,
            new ActivateDeviceRequest(Guid.NewGuid(), "PC 2"),
            CancellationToken.None);
        Assert.True(await service.DeactivateAsync(
            userId,
            first,
            CancellationToken.None));

        var replacement = await service.ActivateAsync(
            userId,
            new ActivateDeviceRequest(Guid.NewGuid(), "PC 3"),
            CancellationToken.None);

        Assert.NotNull(replacement);
        Assert.Equal(2, testDb.Context.DeviceActivations.Count(x => x.IsActive));
    }
    [Fact]
    public async Task ConcurrentSlotClaims_CannotExceedTwoDevices()
    {
        await using var testDb = await TestDatabase.CreateAsync();
        var userId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        testDb.Context.Subscriptions.Add(new SubscriptionEntity
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Plan = "CREATOR",
            Status = "ACTIVE",
            Provider = "MIDTRANS",
            CurrentPeriodEnd = now + (30L * 24 * 60 * 60),
            CreatedAt = now,
            UpdatedAt = now
        });
        await testDb.Context.SaveChangesAsync();

        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var signer = new EntitlementSigner(
            Options.Create(new EntitlementSigningOptions
            {
                PrivateKeyPem = key.ExportECPrivateKeyPem()
            }),
            new TestHostEnvironment());
        var service = new EntitlementService(
            testDb.Context,
            signer,
            new KeyedOperationGate<Guid>());

        Assert.NotNull(await service.ActivateAsync(
            userId,
            new ActivateDeviceRequest(Guid.NewGuid(), "PC 1"),
            CancellationToken.None));

        async Task<bool> ClaimAsync(string name)
        {
            try
            {
                return await service.ActivateAsync(
                    userId,
                    new ActivateDeviceRequest(Guid.NewGuid(), name),
                    CancellationToken.None) is not null;
            }
            catch (DeviceLimitReachedException)
            {
                return false;
            }
        }

        var claims = await Task.WhenAll(
            ClaimAsync("PC 2"),
            ClaimAsync("PC 3"));

        Assert.Single(claims, x => x);
        Assert.Equal(
            2,
            testDb.Context.DeviceActivations.Count(x => x.IsActive));
    }

    [Fact]
    public async Task SevenDayTrial_BlocksReuseAcrossEmailInstallationHardwareAndAccountDeletion()
    {
        await using var testDb = await TestDatabase.CreateAsync();
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var signer = new EntitlementSigner(
            Options.Create(new EntitlementSigningOptions
            {
                PrivateKeyPem = key.ExportECPrivateKeyPem()
            }),
            new TestHostEnvironment());
        var gate = new KeyedOperationGate<Guid>();
        var service = new EntitlementService(testDb.Context, signer, gate);
        var accountDeletion = new Switchly.Licensing.Api.Accounts.AccountDeletionService(testDb.Context, gate);

        var user1 = Guid.NewGuid();
        var inst1 = Guid.NewGuid();
        var hw1 = Hashing.Sha256Hex("windows-machine-guid-1");
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        testDb.Context.Users.Add(new UserAccountEntity
        {
            Id = user1,
            Email = "trial@example.com",
            NormalizedEmail = "TRIAL@EXAMPLE.COM",
            CreatedAt = now,
            UpdatedAt = now
        });
        await testDb.Context.SaveChangesAsync();

        Assert.True(await service.IsTrialEligibleAsync(user1, "TRIAL@EXAMPLE.COM", inst1, hw1, CancellationToken.None));

        var trialToken = await service.StartTrialAsync(
            user1,
            "TRIAL@EXAMPLE.COM",
            new StartTrialRequest(inst1, hw1, "Creator Laptop"),
            CancellationToken.None);

        Assert.True(trialToken.IsTrial);
        Assert.False(trialToken.IsPermanent);
        Assert.True(Switchly.Core.Licensing.SignedEntitlementVerifier.TryVerifyCreator(
            trialToken.Token,
            signer.ExportPublicKeyPem(),
            inst1,
            now + 10,
            out var verifiedPayload));
        Assert.NotNull(verifiedPayload);
        Assert.True(verifiedPayload!.IsTrial);

        // Same email on another PC -> rejected
        Assert.False(await service.IsTrialEligibleAsync(
            user1, "TRIAL@EXAMPLE.COM", Guid.NewGuid(), Hashing.Sha256Hex("other-hw"), CancellationToken.None));

        // Different email on same Windows hardware (even after deleting AppData / new InstallationId) -> rejected
        var user2 = Guid.NewGuid();
        Assert.False(await service.IsTrialEligibleAsync(
            user2, "NEWEMAIL@EXAMPLE.COM", Guid.NewGuid(), hw1, CancellationToken.None));
        await Assert.ThrowsAsync<TrialAlreadyUsedException>(() =>
            service.StartTrialAsync(
                user2,
                "NEWEMAIL@EXAMPLE.COM",
                new StartTrialRequest(Guid.NewGuid(), hw1, "Same PC"),
                CancellationToken.None));

        // Even after deleting account, same email or same hardware still cannot farm trial again
        Assert.True(await accountDeletion.DeleteAsync(user1, CancellationToken.None));
        var recreatedUser = Guid.NewGuid();
        Assert.False(await service.IsTrialEligibleAsync(
            recreatedUser, "TRIAL@EXAMPLE.COM", Guid.NewGuid(), Hashing.Sha256Hex("brand-new-hw"), CancellationToken.None));

        // Gmail +tag and dot aliases map to the same canonical trial email hash (BUG-22).
        Assert.Equal(
            EntitlementService.ComputeCanonicalTrialEmailHash("creator@gmail.com"),
            EntitlementService.ComputeCanonicalTrialEmailHash("c.r.e.a.t.o.r+trial2@googlemail.com"));
    }

    [Fact]
    public async Task PermanentLicense_LocksToFirstWindowsAndBlocksTransferOrDeactivation()
    {
        await using var testDb = await TestDatabase.CreateAsync();
        var userId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        testDb.Context.Subscriptions.Add(new SubscriptionEntity
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Plan = "CREATOR",
            Status = "ACTIVE",
            Provider = "MIDTRANS_PERMANENT",
            IsPermanent = true,
            BoundInstallationHash = null,
            CurrentPeriodEnd = Switchly.Licensing.Api.Billing.SubscriptionMutationService.PermanentSentinelUnixSeconds,
            CreatedAt = now,
            UpdatedAt = now
        });
        await testDb.Context.SaveChangesAsync();

        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var signer = new EntitlementSigner(
            Options.Create(new EntitlementSigningOptions
            {
                PrivateKeyPem = key.ExportECPrivateKeyPem()
            }),
            new TestHostEnvironment());
        var service = new EntitlementService(
            testDb.Context,
            signer,
            new KeyedOperationGate<Guid>());

        var windows1 = Guid.NewGuid();
        var windows2 = Guid.NewGuid();

        var firstActivation = await service.ActivateAsync(
            userId,
            new ActivateDeviceRequest(windows1, "Primary Windows 11"),
            CancellationToken.None);

        Assert.NotNull(firstActivation);
        Assert.True(firstActivation!.IsPermanent);
        Assert.False(firstActivation.IsTrial);
        Assert.Equal(
            EntitlementService.InstallationHash(windows1),
            testDb.Context.Subscriptions.Single().BoundInstallationHash);

        // Re-activating or refreshing on the SAME Windows installation succeeds
        Assert.NotNull(await service.RefreshAsync(userId, windows1, CancellationToken.None));

        // Attempting to activate on a 2nd PC or reinstalled Windows (new InstallationId) is rejected
        await Assert.ThrowsAsync<PermanentLicenseBoundException>(() =>
            service.ActivateAsync(
                userId,
                new ActivateDeviceRequest(windows2, "Reinstalled Windows"),
                CancellationToken.None));

        // Refreshing from a different Windows installation returns null
        Assert.Null(await service.RefreshAsync(userId, windows2, CancellationToken.None));

        // Deactivating the bound permanent Windows installation is forbidden
        await Assert.ThrowsAsync<PermanentLicenseBoundException>(() =>
            service.DeactivateAsync(userId, windows1, CancellationToken.None));
    }
}
