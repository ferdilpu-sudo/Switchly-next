using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Switchly.Licensing.Api.Billing;

public sealed class MidtransClient(
    HttpClient httpClient,
    IOptions<MidtransOptions> options)
{
    private readonly MidtransOptions _options = options.Value;

    public async Task<MidtransSnapResponse> CreateCheckoutAsync(
        string orderId,
        int amountIdr,
        string customerEmail,
        CancellationToken cancellationToken)
    {
        EnsureServerKey();

        var endpoint = _options.UseProduction
            ? "https://app.midtrans.com/snap/v1/transactions"
            : "https://app.sandbox.midtrans.com/snap/v1/transactions";

        var payload = new
        {
            transaction_details = new
            {
                order_id = orderId,
                gross_amount = amountIdr
            },
            customer_details = new
            {
                email = customerEmail
            },
            callbacks = string.IsNullOrWhiteSpace(_options.FinishUrl)
                ? null
                : new { finish = _options.FinishUrl }
        };

        using var request = CreateAuthenticatedRequest(
            HttpMethod.Post,
            endpoint);
        request.Content = JsonContent.Create(payload);

        if (!string.IsNullOrWhiteSpace(_options.NotificationUrl))
        {
            if (!Uri.TryCreate(
                    _options.NotificationUrl.Trim(),
                    UriKind.Absolute,
                    out var notificationUri)
                || notificationUri.Scheme != Uri.UriSchemeHttps)
            {
                throw new InvalidOperationException(
                    "Midtrans:NotificationUrl must be an absolute HTTPS URL.");
            }

            request.Headers.TryAddWithoutValidation(
                "X-Override-Notification",
                notificationUri.ToString());
        }

        using var response = await httpClient.SendAsync(
            request,
            cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new MidtransApiException(
                (int)response.StatusCode,
                body);
        }

        var result = JsonSerializer.Deserialize<MidtransSnapResponse>(body)
            ?? throw new InvalidOperationException(
                "Midtrans returned an empty checkout response.");
        if (string.IsNullOrWhiteSpace(result.RedirectUrl)
            || string.IsNullOrWhiteSpace(result.Token))
        {
            throw new InvalidOperationException(
                "Midtrans checkout response is missing token or redirect URL.");
        }

        return result;
    }

    public async Task<MidtransTransactionStatus> GetStatusAsync(
        string orderId,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(orderId);
        EnsureServerKey();

        var normalizedOrderId = orderId.Trim();
        var baseUrl = _options.UseProduction
            ? "https://api.midtrans.com"
            : "https://api.sandbox.midtrans.com";
        var endpoint =
            $"{baseUrl}/v2/{Uri.EscapeDataString(normalizedOrderId)}/status";

        using var request = CreateAuthenticatedRequest(
            HttpMethod.Get,
            endpoint);
        using var response = await httpClient.SendAsync(
            request,
            cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new MidtransApiException(
                (int)response.StatusCode,
                body);
        }

        MidtransTransactionStatus result;
        try
        {
            result = JsonSerializer.Deserialize<MidtransTransactionStatus>(body)
                ?? throw new InvalidOperationException(
                    "Midtrans returned an empty status response.");
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException(
                "Midtrans returned an invalid status response.",
                ex);
        }

        if (string.IsNullOrWhiteSpace(result.TransactionId)
            || string.IsNullOrWhiteSpace(result.OrderId)
            || string.IsNullOrWhiteSpace(result.GrossAmount)
            || string.IsNullOrWhiteSpace(result.StatusCode)
            || string.IsNullOrWhiteSpace(result.TransactionStatus)
            || !string.Equals(
                result.OrderId,
                normalizedOrderId,
                StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "Midtrans status response is incomplete or mismatched.");
        }

        return result;
    }

    private HttpRequestMessage CreateAuthenticatedRequest(
        HttpMethod method,
        string endpoint)
    {
        var request = new HttpRequestMessage(method, endpoint);
        request.Headers.Accept.Add(
            new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Authorization = new AuthenticationHeaderValue(
            "Basic",
            Convert.ToBase64String(
                Encoding.UTF8.GetBytes($"{_options.ServerKey}:")));
        return request;
    }

    private void EnsureServerKey()
    {
        if (string.IsNullOrWhiteSpace(_options.ServerKey))
            throw new InvalidOperationException("Midtrans:ServerKey is required.");
    }
}

public sealed class MidtransApiException(
    int statusCode,
    string responseBody) : Exception(
        $"Midtrans API returned HTTP {statusCode}.")
{
    public int StatusCode { get; } = statusCode;
    public string ResponseBody { get; } = responseBody;
}
