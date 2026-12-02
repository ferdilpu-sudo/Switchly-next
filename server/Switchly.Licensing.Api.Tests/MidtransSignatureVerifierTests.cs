using System.Security.Cryptography;
using System.Text;
using Switchly.Licensing.Api.Billing;

namespace Switchly.Licensing.Api.Tests;

public sealed class MidtransSignatureVerifierTests
{
    [Fact]
    public void Verify_AcceptsOfficialSignatureShape()
    {
        const string serverKey = "server-secret";
        const string orderId = "sw-m-123";
        const string statusCode = "200";
        const string grossAmount = "35000.00";
        var input = orderId + statusCode + grossAmount + serverKey;
        var signature = Convert.ToHexString(
                SHA512.HashData(Encoding.UTF8.GetBytes(input)))
            .ToLowerInvariant();

        var notification = new MidtransNotification(
            "trx-1",
            orderId,
            grossAmount,
            statusCode,
            signature,
            "settlement",
            "accept");

        Assert.True(MidtransSignatureVerifier.Verify(notification, serverKey));
    }

    [Fact]
    public void Verify_RejectsTamperedAmount()
    {
        const string serverKey = "server-secret";
        var validInput = "sw-m-123" + "200" + "35000.00" + serverKey;
        var signature = Convert.ToHexString(
                SHA512.HashData(Encoding.UTF8.GetBytes(validInput)))
            .ToLowerInvariant();
        var notification = new MidtransNotification(
            "trx-1",
            "sw-m-123",
            "1.00",
            "200",
            signature,
            "settlement",
            "accept");

        Assert.False(MidtransSignatureVerifier.Verify(notification, serverKey));
    }
}
