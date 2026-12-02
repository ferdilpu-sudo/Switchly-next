using Microsoft.AspNetCore.Mvc;
using Switchly.Licensing.Api.Auth;

namespace Switchly.Licensing.Api.Accounts;

public static class AccountEndpoints
{
    public static IEndpointRouteBuilder MapAccountEndpoints(
        this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapDelete("/v1/account", DeleteAccountAsync)
            .RequireRateLimiting("account-sensitive");

        return endpoints;
    }

    private static async Task<IResult> DeleteAccountAsync(
        [FromBody] DeleteAccountRequest request,
        HttpContext context,
        AuthService auth,
        AccountDeletionService deletion,
        CancellationToken cancellationToken)
    {
        if (!string.Equals(
                request.Confirmation,
                "DELETE",
                StringComparison.Ordinal))
        {
            return Results.BadRequest(new
            {
                error = "delete_confirmation_required"
            });
        }

        var user = await auth.AuthenticateAsync(
            context,
            cancellationToken);
        if (user is null)
            return Results.Unauthorized();

        var deleted = await deletion.DeleteAsync(
            user.Id,
            cancellationToken);

        return deleted
            ? Results.Ok(new
            {
                deleted = true,
                billing_records_retained = true
            })
            : Results.NotFound();
    }

}
