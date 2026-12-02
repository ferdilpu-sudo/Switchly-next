using System.Net;
using Microsoft.Extensions.Options;

namespace Switchly.Licensing.Api.Auth;

public static class AuthEndpoints
{
    public static IEndpointRouteBuilder MapAuthEndpoints(
        this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/v1/auth");

        group.MapPost("/request-code", RequestCodeAsync)
            .RequireRateLimiting("auth-request");
        group.MapPost("/verify-code", VerifyCodeAsync)
            .RequireRateLimiting("auth-verify");
        group.MapGet("/me", GetMeAsync)
            .RequireRateLimiting("auth-session");
        group.MapPost("/logout", LogoutAsync)
            .RequireRateLimiting("auth-session");

        return endpoints;
    }

    private static async Task<IResult> RequestCodeAsync(
        HttpContext context,
        RequestCodeRequest request,
        AuthService auth,
        IAuthCodeSender codeSender,
        IOptions<AuthOptions> options,
        IHostEnvironment environment,
        ILogger<AuthService> logger,
        CancellationToken cancellationToken)
    {
        Guid? issuedChallengeId = null;
        try
        {
            var exposeCode = CanExposeDevelopmentCode(
                context,
                environment,
                options.Value);
            var result = await auth.RequestCodeAsync(
                request.Email,
                allowDevelopmentCode: exposeCode,
                cancellationToken);
            issuedChallengeId = result.ChallengeId;

            if (!exposeCode)
            {
                await codeSender.SendAsync(
                    result.ChallengeId,
                    result.Email,
                    result.DeliveryCode,
                    cancellationToken);
            }

            await auth.ConfirmChallengeDeliveryAsync(
                result.ChallengeId,
                cancellationToken);

            return Results.Ok(new
            {
                challenge_id = result.ChallengeId,
                email = result.Email,
                expires_at = result.ExpiresAt,
                development_code = result.DevelopmentCode
            });
        }
        catch (FormatException)
        {
            return Results.BadRequest(new { error = "invalid_email" });
        }
        catch (ArgumentException)
        {
            return Results.BadRequest(new { error = "invalid_email" });
        }
        catch (AuthCodeRateLimitException)
        {
            return Results.Json(
                new { error = "too_many_requests" },
                statusCode: StatusCodes.Status429TooManyRequests);
        }
        catch (AuthCodeDeliveryException)
        {
            if (issuedChallengeId is Guid challengeId)
            {
                try
                {
                    await auth.DiscardChallengeAsync(
                        challengeId,
                        CancellationToken.None);
                }
                catch (Exception cleanupError)
                {
                    logger.LogWarning(
                        cleanupError,
                        "Could not discard undelivered auth challenge {ChallengeId}.",
                        challengeId);
                }
            }

            return Results.Problem(
                "Sign-in email could not be delivered.",
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }

    private static bool CanExposeDevelopmentCode(
        HttpContext context,
        IHostEnvironment environment,
        AuthOptions options)
    {
        var remoteIp = context.Connection.RemoteIpAddress;
        return environment.IsDevelopment()
            && options.ExposeDevelopmentCode
            && remoteIp is not null
            && IPAddress.IsLoopback(remoteIp);
    }

    private static async Task<IResult> VerifyCodeAsync(
        VerifyCodeRequest request,
        AuthService auth,
        CancellationToken cancellationToken)
    {
        if (request.ChallengeId == Guid.Empty
            || string.IsNullOrWhiteSpace(request.Code)
            || request.Code.Length != 6
            || !request.Code.All(char.IsAsciiDigit))
        {
            return Results.BadRequest(new { error = "invalid_code" });
        }

        var session = await auth.VerifyCodeAsync(
            request.ChallengeId,
            request.Code,
            cancellationToken);
        return session is null
            ? Results.Unauthorized()
            : Results.Ok(new
            {
                user_id = session.UserId,
                email = session.Email,
                access_token = session.AccessToken,
                expires_at = session.ExpiresAt
            });
    }

    private static async Task<IResult> LogoutAsync(
        HttpContext context,
        AuthService auth,
        CancellationToken cancellationToken)
    {
        var revoked = await auth.RevokeCurrentSessionAsync(
            context,
            cancellationToken);
        return revoked
            ? Results.Ok(new { signed_out = true })
            : Results.Unauthorized();
    }

    private static async Task<IResult> GetMeAsync(
        HttpContext context,
        AuthService auth,
        CancellationToken cancellationToken)
    {
        var user = await auth.AuthenticateAsync(context, cancellationToken);
        return user is null
            ? Results.Unauthorized()
            : Results.Ok(new
            {
                user_id = user.Id,
                email = user.Email
            });
    }
}
