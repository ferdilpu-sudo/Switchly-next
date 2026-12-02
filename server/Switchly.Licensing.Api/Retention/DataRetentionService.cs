using Microsoft.EntityFrameworkCore;
using Switchly.Licensing.Api.Data;

namespace Switchly.Licensing.Api.Retention;

public sealed class DataRetentionService(
    LicensingDbContext db)
{
    public async Task<DataRetentionResult> PurgeAsync(
        CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var challengeCutoff = now.AddHours(-24).ToUnixTimeSeconds();
        var sessionCutoff = now.AddDays(-30).ToUnixTimeSeconds();
        var inactiveDeviceCutoff =
            now.AddDays(-90).ToUnixTimeSeconds();
        var financialCutoff =
            now.AddYears(-10).ToUnixTimeSeconds();

        var challenges = await db.AuthChallenges
            .Where(x => x.ExpiresAt < challengeCutoff)
            .ExecuteDeleteAsync(cancellationToken);

        var sessions = await db.AuthSessions
            .Where(x =>
                x.ExpiresAt < sessionCutoff
                || (x.RevokedAt != null
                    && x.RevokedAt < sessionCutoff))
            .ExecuteDeleteAsync(cancellationToken);

        var devices = await db.DeviceActivations
            .Where(x =>
                !x.IsActive
                && x.DeactivatedAt != null
                && x.DeactivatedAt < inactiveDeviceCutoff)
            .ExecuteDeleteAsync(cancellationToken);

        var paymentEvents = await db.PaymentEvents
            .Where(x => x.CreatedAt < financialCutoff)
            .ExecuteDeleteAsync(cancellationToken);

        var billingOrders = await db.BillingOrders
            .Where(x => x.CreatedAt < financialCutoff)
            .ExecuteDeleteAsync(cancellationToken);

        return new DataRetentionResult(
            challenges,
            sessions,
            devices,
            paymentEvents,
            billingOrders);
    }
}

public sealed record DataRetentionResult(
    int AuthChallengesDeleted,
    int AuthSessionsDeleted,
    int DeviceActivationsDeleted,
    int PaymentEventsDeleted,
    int BillingOrdersDeleted);
