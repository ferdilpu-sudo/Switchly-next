using System.Net;
using System.Text;
using Microsoft.Extensions.Options;
using Switchly.Licensing.Api.Billing;

namespace Switchly.Licensing.Api.Tests;

public sealed class MidtransClientTests
{
    [Fact]
    public async Task GetStatusAsync_UsesAuthenticatedSandboxStatusEndpoint()
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                """
                {
                  "transaction_id": "trx-1",
                  "order_id": "sw-m-test",
                  "gross_amount": "35000.00",
                  "status_code": "200",
                  "transaction_status": "settlement",
                  "fraud_status": "accept"
                }
                """,
                Encoding.UTF8,
                "application/json")
        };
        using var handler = new RecordingHandler(response);
        using var httpClient = new HttpClient(handler);
        var client = new MidtransClient(
            httpClient,
            Options.Create(new MidtransOptions
            {
                ServerKey = "server-key",
                UseProduction = false
            }));

        var status = await client.GetStatusAsync(
            "sw-m-test",
            CancellationToken.None);

        Assert.Equal("trx-1", status.TransactionId);
        Assert.Equal("settlement", status.TransactionStatus);
        Assert.NotNull(handler.Request);
        Assert.Equal(HttpMethod.Get, handler.Request!.Method);
        Assert.Equal(
            "https://api.sandbox.midtrans.com/v2/sw-m-test/status",
            handler.Request.RequestUri!.AbsoluteUri);
        Assert.Equal("Basic", handler.Request.Headers.Authorization!.Scheme);
        Assert.Equal(
            Convert.ToBase64String(
                Encoding.UTF8.GetBytes("server-key:")),
            handler.Request.Headers.Authorization.Parameter);
    }

    private sealed class RecordingHandler(
        HttpResponseMessage response) : HttpMessageHandler
    {
        internal HttpRequestMessage? Request { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Request = new HttpRequestMessage(
                request.Method,
                request.RequestUri);
            foreach (var header in request.Headers)
            {
                Request.Headers.TryAddWithoutValidation(
                    header.Key,
                    header.Value);
            }

            return Task.FromResult(response);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Request?.Dispose();
                response.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
