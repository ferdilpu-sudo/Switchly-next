using System.Text.Json;
using Microsoft.Extensions.Options;
using Switchly.Licensing.Api.Auth;

namespace Switchly.Licensing.Api.Billing;

public static class BillingEndpoints
{
    public static IEndpointRouteBuilder MapBillingEndpoints(
        this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/v1/billing");
        group.MapPost("/checkout", CreateCheckoutAsync)
            .RequireRateLimiting("billing");
        group.MapPost("/webhooks/midtrans", HandleMidtransWebhookAsync)
            .RequireRateLimiting("midtrans-webhook")
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(64 * 1024));
        return endpoints;
    }

    private static async Task<IResult> CreateCheckoutAsync(
        HttpContext context,
        CreateCheckoutRequest request,
        AuthService auth,
        BillingService billing,
        IOptions<MidtransOptions> options,
        ILogger<BillingService> logger,
        CancellationToken cancellationToken)
    {
        var user = await auth.AuthenticateAsync(context, cancellationToken);
        if (user is null)
            return Results.Unauthorized();

        if (!options.Value.Enabled)
        {
            return Results.Problem(
                "Creator checkout is not enabled.",
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        try
        {
            var checkout = await billing.CreateCheckoutAsync(
                user.Id,
                user.Email,
                request.Cadence,
                cancellationToken);
            return Results.Ok(new
            {
                order_id = checkout.OrderId,
                cadence = checkout.Cadence,
                amount_idr = checkout.AmountIdr,
                redirect_url = checkout.RedirectUrl,
                renewal_mode = checkout.RenewalMode
            });
        }
        catch (ArgumentException)
        {
            return Results.BadRequest(new { error = "invalid_cadence" });
        }
        catch (InvalidOperationException ex)
        {
            logger.LogError(
                ex,
                "Creator checkout could not be created because billing configuration or response validation failed.");
            return Results.Problem(
                "Creator checkout is temporarily unavailable.",
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }
        catch (MidtransApiException ex)
        {
            return Results.Problem(
                $"Midtrans checkout failed with HTTP {ex.StatusCode}.",
                statusCode: StatusCodes.Status502BadGateway);
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning(ex, "Midtrans checkout request failed due to network error.");
            return Results.Problem(
                "Payment provider is temporarily unreachable.",
                statusCode: StatusCodes.Status502BadGateway);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Midtrans checkout request timed out.");
            return Results.Problem(
                "Payment provider timed out.",
                statusCode: StatusCodes.Status504GatewayTimeout);
        }
    }

    private static async Task<IResult> HandleMidtransWebhookAsync(
        HttpRequest request,
        BillingService billing,
        MidtransClient midtrans,
        IOptions<MidtransOptions> options,
        ILogger<BillingService> logger,
        CancellationToken cancellationToken)
    {
        MidtransNotification? notification;
        try
        {
            notification = await JsonSerializer.DeserializeAsync<MidtransNotification>(
                request.Body,
                cancellationToken: cancellationToken);
        }
        catch (JsonException)
        {
            return Results.BadRequest(new { error = "invalid_json" });
        }

        if (notification is null
            || !MidtransSignatureVerifier.Verify(
                notification,
                options.Value.ServerKey))
        {
            return Results.Unauthorized();
        }

        MidtransTransactionStatus verifiedStatus;
        try
        {
            verifiedStatus = await midtrans.GetStatusAsync(
                notification.OrderId,
                cancellationToken);
        }
        catch (MidtransApiException ex)
        {
            logger.LogWarning(
                ex,
                "Midtrans status verification failed for order {OrderId} with HTTP {StatusCode}.",
                notification.OrderId,
                ex.StatusCode);
            return Results.StatusCode(StatusCodes.Status502BadGateway);
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning(
                ex,
                "Midtrans status verification could not reach the provider for order {OrderId}.",
                notification.OrderId);
            return Results.StatusCode(StatusCodes.Status502BadGateway);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(
                ex,
                "Midtrans status verification timed out for order {OrderId}.",
                notification.OrderId);
            return Results.StatusCode(StatusCodes.Status504GatewayTimeout);
        }
        catch (InvalidOperationException ex)
        {
            logger.LogWarning(
                ex,
                "Midtrans status verification returned an invalid response for order {OrderId}.",
                notification.OrderId);
            return Results.StatusCode(StatusCodes.Status502BadGateway);
        }

        var verifiedNotification = new MidtransNotification(
            verifiedStatus.TransactionId,
            verifiedStatus.OrderId,
            verifiedStatus.GrossAmount,
            verifiedStatus.StatusCode,
            notification.SignatureKey,
            verifiedStatus.TransactionStatus,
            verifiedStatus.FraudStatus);

        var result = await billing.ApplyNotificationAsync(
            verifiedNotification,
            cancellationToken);
        return result switch
        {
            WebhookApplyResult.Applied => Results.Ok(new { accepted = true }),
            WebhookApplyResult.Duplicate => Results.Ok(new { accepted = true, duplicate = true }),
            WebhookApplyResult.UnknownOrder => Results.NotFound(new { error = "unknown_order" }),
            WebhookApplyResult.AmountMismatch => Results.BadRequest(new { error = "amount_mismatch" }),
            _ => Results.StatusCode(StatusCodes.Status500InternalServerError)
        };
    }
}
