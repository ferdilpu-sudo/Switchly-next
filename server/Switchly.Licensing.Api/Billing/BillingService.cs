using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Switchly.Core.Licensing;
using Switchly.Licensing.Api.Data;
using Switchly.Licensing.Api.Security;

namespace Switchly.Licensing.Api.Billing;

public sealed class BillingService(
    LicensingDbContext db,
    MidtransClient midtrans,
    SubscriptionMutationService subscriptions,
    KeyedOperationGate<string> orderGate,
    KeyedOperationGate<Guid> accountGate)
{
    public async Task<CheckoutResult> CreateCheckoutAsync(
        Guid userId,
        string email,
        string cadence,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cadence);
        var normalizedCadence = cadence.Trim().ToLowerInvariant();
        var (amount, prefix, renewalMode) = normalizedCadence switch
        {
            "monthly" => (SwitchlyPlans.CreatorMonthlyPriceIdr, "m", "manual_checkout"),
            "annual" => (SwitchlyPlans.CreatorAnnualPriceIdr, "a", "manual_checkout"),
            "permanent" => (SwitchlyPlans.CreatorPermanentPriceIdr, "p", "single_windows_permanent"),
            _ => throw new ArgumentOutOfRangeException(nameof(cadence))
        };

        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var orderId = $"sw-{prefix}-{Guid.NewGuid():N}";
        var order = new BillingOrderEntity
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ProviderOrderId = orderId,
            Cadence = normalizedCadence,
            AmountIdr = amount,
            Status = "CREATING",
            CreatedAt = now,
            UpdatedAt = now
        };
        db.BillingOrders.Add(order);
        await db.SaveChangesAsync(cancellationToken);

        try
        {
            var snap = await midtrans.CreateCheckoutAsync(
                orderId,
                amount,
                email,
                cancellationToken);
            order.Status = "PENDING";
            order.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            await db.SaveChangesAsync(cancellationToken);

            return new CheckoutResult(
                orderId,
                amount,
                normalizedCadence,
                snap.RedirectUrl,
                renewalMode);
        }
        catch
        {
            order.Status = "CHECKOUT_FAILED";
            order.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            await db.SaveChangesAsync(CancellationToken.None);
            throw;
        }
    }

    public Task<WebhookApplyResult> ApplyNotificationAsync(
        MidtransNotification notification,
        CancellationToken cancellationToken) =>
        orderGate.RunAsync(
            notification.OrderId,
            () => ApplyNotificationCoreAsync(
                notification,
                cancellationToken),
            cancellationToken);

    private async Task<WebhookApplyResult> ApplyNotificationCoreAsync(
        MidtransNotification notification,
        CancellationToken cancellationToken)
    {
        var order = await db.BillingOrders.SingleOrDefaultAsync(
            x => x.ProviderOrderId == notification.OrderId,
            cancellationToken);
        if (order is null)
            return WebhookApplyResult.UnknownOrder;

        if (!decimal.TryParse(
                notification.GrossAmount,
                NumberStyles.Number,
                CultureInfo.InvariantCulture,
                out var grossAmount)
            || grossAmount != order.AmountIdr)
        {
            return WebhookApplyResult.AmountMismatch;
        }

        var eventExists = await db.PaymentEvents.AnyAsync(
            x => x.Provider == "MIDTRANS"
                 && x.ProviderEventId == notification.TransactionId
                 && x.TransactionStatus == notification.TransactionStatus,
            cancellationToken);
        if (eventExists && !ShouldReprocessDuplicate(order, notification))
            return WebhookApplyResult.Duplicate;

        return await accountGate.RunAsync(
            order.UserId,
            () => ApplyOrderNotificationAsync(
                order,
                notification,
                recordEvent: !eventExists,
                cancellationToken),
            cancellationToken);
    }

    private async Task<WebhookApplyResult> ApplyOrderNotificationAsync(
        BillingOrderEntity order,
        MidtransNotification notification,
        bool recordEvent,
        CancellationToken cancellationToken)
    {
        await db.Entry(order).ReloadAsync(cancellationToken);
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (recordEvent)
        {
            db.PaymentEvents.Add(new PaymentEventEntity
            {
                Id = Guid.NewGuid(),
                Provider = "MIDTRANS",
                ProviderEventId = notification.TransactionId,
                ProviderOrderId = notification.OrderId,
                TransactionStatus = notification.TransactionStatus,
                CreatedAt = now
            });
        }

        order.ProviderTransactionId = notification.TransactionId;

        if (order.UserId != Guid.Empty
            && BillingNotificationPolicy.ShouldApplyEntitlement(
                order.Status,
                order.EntitlementAppliedAt,
                notification))
        {
            await subscriptions.ActivateFromOrderAsync(
                order,
                now,
                cancellationToken);
            order.EntitlementAppliedAt = now;
        }
        else if (order.UserId != Guid.Empty
                 && order.EntitlementAppliedAt is not null
                 && BillingNotificationPolicy.IsReversal(notification))
        {
            await subscriptions.MarkForReviewAsync(
                order.UserId,
                now,
                cancellationToken);
        }

        order.Status = BillingNotificationPolicy.ResolveOrderStatus(
            order.Status,
            notification);
        order.UpdatedAt = now;

        await db.SaveChangesAsync(cancellationToken);
        return WebhookApplyResult.Applied;
    }

    private static bool ShouldReprocessDuplicate(
        BillingOrderEntity order,
        MidtransNotification notification) =>
        order.EntitlementAppliedAt is null
        && !BillingNotificationPolicy.IsTerminalReversal(order.Status)
        && BillingNotificationPolicy.IsSuccessful(notification);
}

public enum WebhookApplyResult
{
    Applied,
    Duplicate,
    UnknownOrder,
    AmountMismatch
}
