using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Switchly.Licensing.Api.Auth;

namespace Switchly.Licensing.Api.Tests;

public sealed class ResendAuthCodeSenderTests
{
    [Fact]
    public async Task SendAsync_SendsCodeWithoutLeakingApiKeyIntoBody()
    {
        HttpRequestMessage? captured = null;
        string? body = null;
        var handler = new StubHandler(async request =>
        {
            captured = request;
            body = await request.Content!.ReadAsStringAsync();
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        using var http = new HttpClient(handler)
        {
            BaseAddress = new Uri("https://api.resend.com/")
        };
        var sender = new ResendAuthCodeSender(
            http,
            Options.Create(new AuthEmailOptions
            {
                ApiKey = "re_test_secret",
                FromAddress = "Switchly <login@switchly.site>"
            }));
        var challengeId = Guid.NewGuid();

        await sender.SendAsync(
            challengeId,
            "creator@example.com",
            "123456",
            CancellationToken.None);

        Assert.NotNull(captured);
        Assert.Equal(HttpMethod.Post, captured.Method);
        Assert.Equal("Bearer", captured.Headers.Authorization!.Scheme);
        Assert.Equal("re_test_secret", captured.Headers.Authorization.Parameter);
        Assert.Contains($"switchly-auth-{challengeId:N}",
            captured.Headers.GetValues("Idempotency-Key"));
        using var json = JsonDocument.Parse(body!);
        Assert.Equal("creator@example.com",
            json.RootElement.GetProperty("to")[0].GetString());
        Assert.Contains("123456", json.RootElement.GetProperty("text").GetString());
        Assert.DoesNotContain("re_test_secret", body);
    }

    [Fact]
    public async Task SendAsync_ProviderFailureThrowsDeliveryException()
    {
        var handler = new StubHandler(_ => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.TooManyRequests)));
        using var http = new HttpClient(handler)
        {
            BaseAddress = new Uri("https://api.resend.com/")
        };
        var sender = new ResendAuthCodeSender(
            http,
            Options.Create(new AuthEmailOptions
            {
                ApiKey = "re_test_secret",
                FromAddress = "Switchly <login@switchly.site>"
            }));

        await Assert.ThrowsAsync<AuthCodeDeliveryException>(() =>
            sender.SendAsync(
                Guid.NewGuid(),
                "creator@example.com",
                "123456",
                CancellationToken.None));
    }

    private sealed class StubHandler(
        Func<HttpRequestMessage, Task<HttpResponseMessage>> handler)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) => handler(request);
    }
}
