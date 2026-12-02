using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.Options;

namespace Switchly.Licensing.Api.Auth;

public sealed class ResendAuthCodeSender(
    HttpClient httpClient,
    IOptions<AuthEmailOptions> options) : IAuthCodeSender
{
    private readonly AuthEmailOptions _options = options.Value;

    public async Task SendAsync(
        Guid challengeId,
        string email,
        string code,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(_options.ApiKey)
            || string.IsNullOrWhiteSpace(_options.FromAddress))
        {
            throw new AuthCodeDeliveryException(
                "Auth email delivery is not configured.");
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, "emails");
        request.Headers.Authorization =
            new AuthenticationHeaderValue("Bearer", _options.ApiKey);
        request.Headers.TryAddWithoutValidation(
            "Idempotency-Key",
            $"switchly-auth-{challengeId:N}");
        request.Content = JsonContent.Create(new
        {
            from = _options.FromAddress,
            to = new[] { email },
            subject = "Your Switchly sign-in code",
            text = $"Your Switchly sign-in code is {code}. It expires in 10 minutes. If you did not request this code, you can ignore this email."
        });

        try
        {
            using var response = await httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                throw new AuthCodeDeliveryException(
                    $"Email provider returned HTTP {(int)response.StatusCode}.");
            }
        }
        catch (AuthCodeDeliveryException)
        {
            throw;
        }
        catch (Exception ex) when (
            ex is HttpRequestException
                or TaskCanceledException)
        {
            throw new AuthCodeDeliveryException(
                "Auth email provider is unavailable.",
                ex);
        }
    }
}
