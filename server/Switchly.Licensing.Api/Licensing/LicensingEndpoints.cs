using Switchly.Licensing.Api.Auth;

namespace Switchly.Licensing.Api.Licensing;

public static class LicensingEndpoints
{
    public static IEndpointRouteBuilder MapLicensingEndpoints(
        this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/v1/licensing")
            .RequireRateLimiting("licensing");
        group.MapGet("/public-key", GetPublicKey);
        group.MapGet("/trial/eligibility", GetTrialEligibilityAsync);
        group.MapPost("/trial/start", StartTrialAsync);
        group.MapPost("/devices/activate", ActivateAsync);
        group.MapGet("/devices", ListDevicesAsync);
        group.MapPost("/devices/{activationId:guid}/deactivate", DeactivateByIdAsync);
        group.MapPost("/devices/deactivate", DeactivateAsync);
        group.MapGet("/entitlement", RefreshAsync);
        return endpoints;
    }

    private static IResult GetPublicKey(EntitlementSigner signer) =>
        Results.Ok(new
        {
            algorithm = "ECDSA_P256_SHA256",
            public_key_pem = signer.ExportPublicKeyPem()
        });

    private static async Task<IResult> GetTrialEligibilityAsync(
        HttpContext context,
        Guid installationId,
        string? hardwareHash,
        AuthService auth,
        EntitlementService entitlements,
        CancellationToken cancellationToken)
    {
        var user = await auth.AuthenticateAsync(context, cancellationToken);
        if (user is null)
            return Results.Unauthorized();

        var eligible = await entitlements.IsTrialEligibleAsync(
            user.Id,
            user.Email,
            installationId,
            hardwareHash,
            cancellationToken);
        return Results.Ok(new { eligible });
    }

    private static async Task<IResult> StartTrialAsync(
        HttpContext context,
        StartTrialRequest request,
        AuthService auth,
        EntitlementService entitlements,
        CancellationToken cancellationToken)
    {
        var user = await auth.AuthenticateAsync(context, cancellationToken);
        if (user is null)
            return Results.Unauthorized();

        try
        {
            var token = await entitlements.StartTrialAsync(
                user.Id,
                user.Email,
                request,
                cancellationToken);
            return Results.Ok(ToResponse(token));
        }
        catch (TrialAlreadyUsedException)
        {
            return Results.Json(
                new { error = "trial_already_used" },
                statusCode: StatusCodes.Status409Conflict);
        }
        catch (ArgumentException)
        {
            return Results.BadRequest(new { error = "invalid_installation_id" });
        }
    }

    private static async Task<IResult> ActivateAsync(
        HttpContext context,
        ActivateDeviceRequest request,
        AuthService auth,
        EntitlementService entitlements,
        CancellationToken cancellationToken)
    {
        var user = await auth.AuthenticateAsync(context, cancellationToken);
        if (user is null)
            return Results.Unauthorized();

        try
        {
            var token = await entitlements.ActivateAsync(
                user.Id,
                request,
                cancellationToken);
            return token is null
                ? Results.Json(
                    new { error = "creator_subscription_required" },
                    statusCode: StatusCodes.Status403Forbidden)
                : Results.Ok(ToResponse(token));
        }
        catch (PermanentLicenseBoundException)
        {
            return Results.Json(
                new { error = "permanent_bound_to_other_windows" },
                statusCode: StatusCodes.Status409Conflict);
        }
        catch (DeviceLimitReachedException ex)
        {
            return Results.Json(
                new
                {
                    error = "device_limit_reached",
                    max_devices = ex.Limit
                },
                statusCode: StatusCodes.Status409Conflict);
        }
        catch (ArgumentException)
        {
            return Results.BadRequest(new { error = "invalid_installation_id" });
        }
    }

    private static async Task<IResult> ListDevicesAsync(
        HttpContext context,
        Guid installationId,
        AuthService auth,
        DeviceManagementService devices,
        CancellationToken cancellationToken)
    {
        var user = await auth.AuthenticateAsync(context, cancellationToken);
        if (user is null)
            return Results.Unauthorized();

        var result = await devices.ListAsync(
            user.Id,
            installationId,
            cancellationToken);
        return Results.Ok(result.Select(device => new
        {
            device_id = device.Id,
            device_name = device.DeviceName,
            is_current = device.IsCurrent,
            last_seen_at = device.LastSeenAt,
            is_locked_permanent = device.IsLockedPermanent
        }));
    }

    private static async Task<IResult> DeactivateByIdAsync(
        HttpContext context,
        Guid activationId,
        AuthService auth,
        DeviceManagementService devices,
        CancellationToken cancellationToken)
    {
        var user = await auth.AuthenticateAsync(context, cancellationToken);
        if (user is null)
            return Results.Unauthorized();
        if (activationId == Guid.Empty)
            return Results.BadRequest(new { error = "invalid_device_id" });

        try
        {
            var removed = await devices.DeactivateAsync(
                user.Id,
                activationId,
                cancellationToken);
            return removed
                ? Results.Ok(new { deactivated = true })
                : Results.NotFound(new { error = "device_not_found" });
        }
        catch (PermanentLicenseBoundException)
        {
            return Results.Json(
                new { error = "permanent_device_locked" },
                statusCode: StatusCodes.Status409Conflict);
        }
    }

    private static async Task<IResult> RefreshAsync(
        HttpContext context,
        Guid installationId,
        AuthService auth,
        EntitlementService entitlements,
        CancellationToken cancellationToken)
    {
        var user = await auth.AuthenticateAsync(context, cancellationToken);
        if (user is null)
            return Results.Unauthorized();

        try
        {
            var token = await entitlements.RefreshAsync(
                user.Id,
                installationId,
                cancellationToken);
            return token is null
                ? Results.Json(
                    new { error = "active_device_or_subscription_required" },
                    statusCode: StatusCodes.Status403Forbidden)
                : Results.Ok(ToResponse(token));
        }
        catch (ArgumentException)
        {
            return Results.BadRequest(new { error = "invalid_installation_id" });
        }
    }

    private static async Task<IResult> DeactivateAsync(
        HttpContext context,
        DeactivateDeviceRequest request,
        AuthService auth,
        EntitlementService entitlements,
        CancellationToken cancellationToken)
    {
        var user = await auth.AuthenticateAsync(context, cancellationToken);
        if (user is null)
            return Results.Unauthorized();

        if (request.InstallationId == Guid.Empty)
            return Results.BadRequest(new { error = "invalid_installation_id" });

        try
        {
            var removed = await entitlements.DeactivateAsync(
                user.Id,
                request.InstallationId,
                cancellationToken);
            return Results.Ok(new { deactivated = removed });
        }
        catch (PermanentLicenseBoundException)
        {
            return Results.Json(
                new { error = "permanent_device_locked" },
                statusCode: StatusCodes.Status409Conflict);
        }
    }

    private static object ToResponse(SignedEntitlement token) => new
    {
        plan = token.Plan,
        entitlement_token = token.Token,
        expires_at = token.ExpiresAt,
        is_permanent = token.IsPermanent,
        is_trial = token.IsTrial,
        subscription_period_end = token.SubscriptionPeriodEnd
    };
}
