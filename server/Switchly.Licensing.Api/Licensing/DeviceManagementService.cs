using Microsoft.EntityFrameworkCore;
using Switchly.Licensing.Api.Data;
using Switchly.Licensing.Api.Security;

namespace Switchly.Licensing.Api.Licensing;

public sealed class DeviceManagementService(
    LicensingDbContext db,
    KeyedOperationGate<Guid> operationGate)
{
    public async Task<IReadOnlyList<DeviceActivationInfo>> ListAsync(
        Guid userId,
        Guid currentInstallationId,
        CancellationToken cancellationToken)
    {
        var currentHash = currentInstallationId == Guid.Empty
            ? null
            : EntitlementService.InstallationHash(currentInstallationId);

        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var sub = await db.Subscriptions
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.UserId == userId && x.Status == "ACTIVE" && x.CurrentPeriodEnd > now,
                cancellationToken);
        var lockedHash = sub is { IsPermanent: true } ? sub.BoundInstallationHash : null;

        return await db.DeviceActivations
            .AsNoTracking()
            .Where(x => x.UserId == userId && x.IsActive)
            .OrderByDescending(x => x.LastSeenAt)
            .Select(x => new DeviceActivationInfo(
                x.Id,
                x.DeviceName,
                currentHash != null && x.InstallationHash == currentHash,
                x.LastSeenAt,
                lockedHash != null && x.InstallationHash == lockedHash))
            .ToListAsync(cancellationToken);
    }

    public Task<bool> DeactivateAsync(
        Guid userId,
        Guid activationId,
        CancellationToken cancellationToken) =>
        operationGate.RunAsync(
            userId,
            async () =>
            {
                var activation = await db.DeviceActivations.SingleOrDefaultAsync(
                    x => x.Id == activationId
                         && x.UserId == userId
                         && x.IsActive,
                    cancellationToken);
                if (activation is null)
                    return false;

                var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                var sub = await db.Subscriptions.SingleOrDefaultAsync(
                    x => x.UserId == userId && x.Status == "ACTIVE" && x.CurrentPeriodEnd > now,
                    cancellationToken);
                if (sub is { IsPermanent: true }
                    && string.Equals(sub.BoundInstallationHash, activation.InstallationHash, StringComparison.OrdinalIgnoreCase))
                {
                    throw new PermanentLicenseBoundException();
                }

                activation.IsActive = false;
                activation.DeactivatedAt = now;
                await db.SaveChangesAsync(cancellationToken);
                return true;
            },
            cancellationToken);
}
