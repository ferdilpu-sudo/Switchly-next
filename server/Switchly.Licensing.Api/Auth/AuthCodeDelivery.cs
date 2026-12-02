namespace Switchly.Licensing.Api.Auth;

public interface IAuthCodeSender
{
    Task SendAsync(
        Guid challengeId,
        string email,
        string code,
        CancellationToken cancellationToken);
}

public sealed class AuthEmailOptions
{
    public string ApiKey { get; set; } = string.Empty;
    public string FromAddress { get; set; } = "Switchly <login@switchly.site>";
}

public sealed class AuthCodeDeliveryException(string message, Exception? inner = null)
    : Exception(message, inner);
