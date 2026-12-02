namespace Switchly.Licensing.Api.Billing;

internal static class BillingNotificationPolicy
{
    internal static bool IsSuccessful(MidtransNotification notification) =>
        notification.StatusCode == "200"
        && notification.TransactionStatus is "capture" or "settlement"
        && (string.IsNullOrWhiteSpace(notification.FraudStatus)
            || notification.FraudStatus.Equals(
                "accept",
                StringComparison.OrdinalIgnoreCase));

    internal static bool IsReversal(MidtransNotification notification) =>
        notification.TransactionStatus is
            "cancel"
            or "refund"
            or "partial_refund"
            or "chargeback"
            or "partial_chargeback";

    internal static bool IsTerminalReversal(string status) =>
        status is
            "CANCEL"
            or "REFUND"
            or "PARTIAL_REFUND"
            or "CHARGEBACK"
            or "PARTIAL_CHARGEBACK";

    internal static bool ShouldApplyEntitlement(
        string currentStatus,
        long? entitlementAppliedAt,
        MidtransNotification notification) =>
        entitlementAppliedAt is null
        && !IsTerminalReversal(currentStatus)
        && IsSuccessful(notification);

    internal static string ResolveOrderStatus(
        string currentStatus,
        MidtransNotification notification)
    {
        if (IsTerminalReversal(currentStatus))
            return currentStatus;

        if (IsReversal(notification))
            return notification.TransactionStatus.Trim().ToUpperInvariant();

        if (IsSuccessful(notification))
            return "PAID";

        if (string.Equals(currentStatus, "PAID", StringComparison.Ordinal))
            return currentStatus;

        return notification.TransactionStatus.Trim().ToUpperInvariant();
    }
}
