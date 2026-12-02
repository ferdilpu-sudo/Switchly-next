using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using Switchly.Licensing.Api.Licensing;

namespace Switchly.Licensing.Api.Tests;

public sealed class EntitlementSignerTests
{
    [Fact]
    public void SignAndVerify_RoundTripsPayload()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var signer = new EntitlementSigner(
            Options.Create(new EntitlementSigningOptions
            {
                PrivateKeyPem = key.ExportECPrivateKeyPem()
            }),
            new TestHostEnvironment());
        var payload = CreatePayload();

        var signed = signer.Sign(payload);
        var valid = EntitlementSigner.Verify(
            signed.Token,
            signer.ExportPublicKeyPem(),
            out var decoded);

        Assert.True(valid);
        Assert.Equal(payload, decoded);
    }

    [Fact]
    public void SignAndVerify_LoadsPrivateKeyFromFile()
    {
        var path = Path.GetTempFileName();
        try
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            File.WriteAllText(path, key.ExportPkcs8PrivateKeyPem());
            using var signer = new EntitlementSigner(
                Options.Create(new EntitlementSigningOptions
                {
                    PrivateKeyPath = path
                }),
                new TestHostEnvironment());

            var signed = signer.Sign(CreatePayload());
            Assert.True(EntitlementSigner.Verify(
                signed.Token,
                signer.ExportPublicKeyPem(),
                out _));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Verify_RejectsTamperedPayload()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var signer = new EntitlementSigner(
            Options.Create(new EntitlementSigningOptions
            {
                PrivateKeyPem = key.ExportECPrivateKeyPem()
            }),
            new TestHostEnvironment());
        var signed = signer.Sign(CreatePayload());
        var parts = signed.Token.Split('.');
        var tampered = (parts[0][0] == 'A' ? "B" : "A")
            + parts[0][1..]
            + "."
            + parts[1];

        Assert.False(EntitlementSigner.Verify(
            tampered,
            signer.ExportPublicKeyPem(),
            out _));
    }

    private static EntitlementPayload CreatePayload() => new(
        1,
        Guid.NewGuid(),
        "Creator",
        new string('a', 64),
        100,
        200,
        int.MaxValue,
        int.MaxValue,
        int.MaxValue,
        true,
        true);
}
