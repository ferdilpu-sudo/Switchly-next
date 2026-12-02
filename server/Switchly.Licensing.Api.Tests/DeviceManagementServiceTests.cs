using Switchly.Licensing.Api.Data;
using Switchly.Licensing.Api.Licensing;
using Switchly.Licensing.Api.Security;

namespace Switchly.Licensing.Api.Tests;

public sealed class DeviceManagementServiceTests
{
    [Fact]
    public async Task List_MarksCurrentInstallation()
    {
        await using var testDb = await TestDatabase.CreateAsync();
        var userId = Guid.NewGuid();
        var installationId = Guid.NewGuid();
        testDb.Context.DeviceActivations.Add(new DeviceActivationEntity
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            InstallationHash =
                EntitlementService.InstallationHash(installationId),
            DeviceName = "Current PC",
            IsActive = true,
            CreatedAt = 1,
            LastSeenAt = 2
        });
        await testDb.Context.SaveChangesAsync();

        var service = CreateService(testDb.Context);
        var devices = await service.ListAsync(
            userId,
            installationId,
            CancellationToken.None);

        var device = Assert.Single(devices);
        Assert.True(device.IsCurrent);
        Assert.Equal("Current PC", device.DeviceName);
    }

    [Fact]
    public async Task Deactivate_OnlyTouchesOwnedDevice()
    {
        await using var testDb = await TestDatabase.CreateAsync();
        var userId = Guid.NewGuid();
        var device = new DeviceActivationEntity
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            InstallationHash = "owned",
            DeviceName = "PC",
            IsActive = true,
            CreatedAt = 1,
            LastSeenAt = 2
        };
        testDb.Context.DeviceActivations.Add(device);
        await testDb.Context.SaveChangesAsync();

        var service = CreateService(testDb.Context);
        Assert.False(await service.DeactivateAsync(
            Guid.NewGuid(),
            device.Id,
            CancellationToken.None));
        Assert.True(device.IsActive);

        Assert.True(await service.DeactivateAsync(
            userId,
            device.Id,
            CancellationToken.None));
        Assert.False(device.IsActive);
    }

    [Fact]
    public async Task PermanentBoundDevice_IsMarkedLockedAndCannotBeDeactivated()
    {
        await using var testDb = await TestDatabase.CreateAsync();
        var userId = Guid.NewGuid();
        var installationId = Guid.NewGuid();
        var instHash = EntitlementService.InstallationHash(installationId);
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        testDb.Context.Subscriptions.Add(new SubscriptionEntity
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Plan = "CREATOR",
            Status = "ACTIVE",
            Provider = "MIDTRANS_PERMANENT",
            IsPermanent = true,
            BoundInstallationHash = instHash,
            CurrentPeriodEnd = now + 86400,
            CreatedAt = now,
            UpdatedAt = now
        });
        var device = new DeviceActivationEntity
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            InstallationHash = instHash,
            DeviceName = "Bound PC",
            IsActive = true,
            CreatedAt = now,
            LastSeenAt = now
        };
        testDb.Context.DeviceActivations.Add(device);
        await testDb.Context.SaveChangesAsync();

        var service = CreateService(testDb.Context);
        var listed = Assert.Single(await service.ListAsync(userId, installationId, CancellationToken.None));
        Assert.True(listed.IsLockedPermanent);

        await Assert.ThrowsAsync<PermanentLicenseBoundException>(() =>
            service.DeactivateAsync(userId, device.Id, CancellationToken.None));
    }

    private static DeviceManagementService CreateService(
        LicensingDbContext db) =>
        new(db, new KeyedOperationGate<Guid>());
}
