using Microsoft.EntityFrameworkCore;
using Switchly.Licensing.Api.Data;
using Switchly.Licensing.Api.Security;

namespace Switchly.Licensing.Api.Accounts;

public sealed class AccountDeletionService(
    LicensingDbContext db,
    KeyedOperationGate<Guid> operationGate)
{
    public Task<bool> DeleteAsync(
        Guid userId,
        CancellationToken cancellationToken) =>
        operationGate.RunAsync(
            userId,
            () => DeleteCoreAsync(userId, cancellationToken),
            cancellationToken);

    private async Task<bool> DeleteCoreAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        var user = await db.Users.SingleOrDefaultAsync(
            x => x.Id == userId,
            cancellationToken);
        if (user is null)
            return false;

        await using var transaction =
            await db.Database.BeginTransactionAsync(cancellationToken);

        var billingOrders = await db.BillingOrders
            .Where(x => x.UserId == userId)
            .ToListAsync(cancellationToken);

        foreach (var order in billingOrders)
            order.UserId = Guid.Empty;

        await db.AuthChallenges
            .Where(x => x.UserId == userId)
            .ExecuteDeleteAsync(cancellationToken);

        await db.AuthSessions
            .Where(x => x.UserId == userId)
            .ExecuteDeleteAsync(cancellationToken);

        await db.Subscriptions
            .Where(x => x.UserId == userId)
            .ExecuteDeleteAsync(cancellationToken);

        await db.DeviceActivations
            .Where(x => x.UserId == userId)
            .ExecuteDeleteAsync(cancellationToken);

        db.Users.Remove(user);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return true;
    }
}
