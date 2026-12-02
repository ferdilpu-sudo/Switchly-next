using System.Text.Json.Serialization;

namespace Switchly.Licensing.Api.Billing;

public sealed class MidtransOptions
{
    public bool Enabled { get; set; }
    public string ServerKey { get; set; } = string.Empty;
    public bool UseProduction { get; set; }
    public string FinishUrl { get; set; } = string.Empty;
    public string NotificationUrl { get; set; } = string.Empty;
}

public sealed record CreateCheckoutRequest(string Cadence);

public sealed record CheckoutResult(
    string OrderId,
    int AmountIdr,
    string Cadence,
    string RedirectUrl,
    string RenewalMode);

public sealed record MidtransSnapResponse(
    [property: JsonPropertyName("token")] string Token,
    [property: JsonPropertyName("redirect_url")] string RedirectUrl);

public sealed record MidtransNotification(
    [property: JsonPropertyName("transaction_id")] string TransactionId,
    [property: JsonPropertyName("order_id")] string OrderId,
    [property: JsonPropertyName("gross_amount")] string GrossAmount,
    [property: JsonPropertyName("status_code")] string StatusCode,
    [property: JsonPropertyName("signature_key")] string SignatureKey,
    [property: JsonPropertyName("transaction_status")] string TransactionStatus,
    [property: JsonPropertyName("fraud_status")] string? FraudStatus);

public sealed record MidtransTransactionStatus(
    [property: JsonPropertyName("transaction_id")] string TransactionId,
    [property: JsonPropertyName("order_id")] string OrderId,
    [property: JsonPropertyName("gross_amount")] string GrossAmount,
    [property: JsonPropertyName("status_code")] string StatusCode,
    [property: JsonPropertyName("transaction_status")] string TransactionStatus,
    [property: JsonPropertyName("fraud_status")] string? FraudStatus);
