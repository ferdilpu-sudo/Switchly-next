using Microsoft.EntityFrameworkCore;
using Switchly.Licensing.Api.Data;

namespace Switchly.Licensing.Api.Billing;

public sealed class SubscriptionMutationService(
    LicensingDbContext db)
{
    // 2100-01-01T00:00:00Z Unix seconds for single-Windows-bound permanent licenses.
    public const long PermanentSentinelUnixSeconds = 4102444800L;

    public async Task ActivateFromOrderAsync(
        BillingOrderEntity order,
        long now,
        CancellationToken cancellationToken)
    {
        var subscription = await db.Subscriptions.SingleOrDefaultAsync(
            x => x.UserId == order.UserId,
            cancellationToken);

        var isPermanentOrder = string.Equals(order.Cadence, "permanent", StringComparison.OrdinalIgnoreCase);

        if (subscription is null)
        {
            subscription = new SubscriptionEntity
            {
                Id = Guid.NewGuid(),
                UserId = order.UserId,
                Plan = "CREATOR",
                Status = "ACTIVE",
                Provider = isPermanentOrder ? "MIDTRANS_PERMANENT" : "MIDTRANS",
                CreatedAt = now
            };
            db.Subscriptions.Add(subscription);
        }

        if (isPermanentOrder)
        {
            subscription.Plan = "CREATOR";
            subscription.Status = "ACTIVE";
            subscription.Provider = "MIDTRANS_PERMANENT";
            subscription.IsPermanent = true;
            subscription.BoundInstallationHash = null;
            subscription.CurrentPeriodEnd = PermanentSentinelUnixSeconds;
            subscription.UpdatedAt = now;
            return;
        }

        // Never downgrade or erase an active Creator Permanent license if a non-permanent order arrives.
        if (subscription.IsPermanent
            && string.Equals(subscription.Status, "ACTIVE", StringComparison.OrdinalIgnoreCase))
        {
            subscription.UpdatedAt = now;
            return;
        }

        // Only stack onto remaining period when the existing subscription is ACTIVE (never resurrect REVIEW/refunded time).
        var isCurrentlyActive = string.Equals(subscription.Status, "ACTIVE", StringComparison.OrdinalIgnoreCase);
        var baseline = isCurrentlyActive && subscription.CurrentPeriodEnd > now && !subscription.IsPermanent
            ? DateTimeOffset.FromUnixTimeSeconds(subscription.CurrentPeriodEnd)
            : DateTimeOffset.FromUnixTimeSeconds(now);

        var newEnd = string.Equals(order.Cadence, "annual", StringComparison.OrdinalIgnoreCase)
            ? baseline.AddYears(1)
            : baseline.AddMonths(1);

        subscription.Plan = "CREATOR";
        subscription.Status = "ACTIVE";
        subscription.Provider = "MIDTRANS";
        subscription.IsPermanent = false;
        subscription.BoundInstallationHash = null;
        subscription.CurrentPeriodEnd = newEnd.ToUnixTimeSeconds();
        subscription.UpdatedAt = now;
    }

    public async Task MarkForReviewAsync(
        Guid userId,
        long now,
        CancellationToken cancellationToken)
    {
        var subscription = await db.Subscriptions.SingleOrDefaultAsync(
            x => x.UserId == userId,
            cancellationToken);
        if (subscription is null)
            return;

        subscription.Status = "REVIEW";
        subscription.UpdatedAt = now;
    }
}
