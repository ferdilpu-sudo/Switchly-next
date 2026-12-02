namespace Switchly.Licensing.Api.Auth;

public sealed record RequestCodeRequest(string Email);
public sealed record VerifyCodeRequest(Guid ChallengeId, string Code);

public sealed record RequestCodeResult(
    Guid ChallengeId,
    string Email,
    long ExpiresAt,
    string DeliveryCode,
    string? DevelopmentCode);

public sealed record AuthSessionResult(
    Guid UserId,
    string Email,
    string AccessToken,
    long ExpiresAt);

public sealed record AuthenticatedUser(
    Guid Id,
    string Email);

public sealed class AuthOptions
{
    public string CodePepper { get; set; } = string.Empty;
    public bool ExposeDevelopmentCode { get; set; }
}

public sealed class AuthCodeRateLimitException : Exception
{
    public AuthCodeRateLimitException()
        : base("Too many sign-in codes were requested for this email.")
    {
    }
}
