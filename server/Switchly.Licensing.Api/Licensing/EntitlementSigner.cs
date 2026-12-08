using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Switchly.Licensing.Api.Security;

namespace Switchly.Licensing.Api.Licensing;

public sealed class EntitlementSigner : IDisposable
{
    private readonly ECDsa _key;
    private readonly object _signGate = new();

    public EntitlementSigner(
        IOptions<EntitlementSigningOptions> options,
        IHostEnvironment environment)
    {
        var configured = options.Value;
        var pem = LoadPem(configured);
        if (!string.IsNullOrWhiteSpace(pem))
        {
            _key = ECDsa.Create();
            _key.ImportFromPem(pem);
            return;
        }

        if (!environment.IsDevelopment())
        {
            throw new InvalidOperationException(
                "A persistent entitlement signing key is required outside Development.");
        }

        _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    }

    public SignedEntitlement Sign(EntitlementPayload payload)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(payload);
        byte[] signature;
        lock (_signGate)
        {
            signature = _key.SignData(json, HashAlgorithmName.SHA256);
        }

        var token =
            $"{Hashing.Base64UrlEncode(json)}.{Hashing.Base64UrlEncode(signature)}";
        return new SignedEntitlement(
            token,
            payload.ExpiresAt,
            payload.Plan,
            payload.IsPermanent,
            payload.IsTrial,
            payload.SubscriptionPeriodEnd);
    }

    public string ExportPublicKeyPem()
    {
        lock (_signGate)
        {
            return _key.ExportSubjectPublicKeyInfoPem();
        }
    }

    public static bool Verify(
        string token,
        string publicKeyPem,
        out EntitlementPayload? payload)
    {
        payload = null;
        var parts = token.Split('.');
        if (parts.Length != 2)
            return false;

        try
        {
            var json = Hashing.Base64UrlDecode(parts[0]);
            var signature = Hashing.Base64UrlDecode(parts[1]);
            using var verifier = ECDsa.Create();
            verifier.ImportFromPem(publicKeyPem);
            if (!verifier.VerifyData(
                    json,
                    signature,
                    HashAlgorithmName.SHA256))
            {
                return false;
            }

            payload = JsonSerializer.Deserialize<EntitlementPayload>(json);
            return payload is not null;
        }
        catch (Exception ex) when (
            ex is FormatException
                or CryptographicException
                or JsonException)
        {
            return false;
        }
    }

    public void Dispose() => _key.Dispose();

    private static string? LoadPem(EntitlementSigningOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.PrivateKeyPath))
        {
            try
            {
                return File.ReadAllText(options.PrivateKeyPath.Trim());
            }
            catch (Exception ex) when (
                ex is IOException or UnauthorizedAccessException)
            {
                throw new InvalidOperationException(
                    "Could not read the entitlement signing key file.",
                    ex);
            }
        }

        return options.PrivateKeyPem?.Replace("\\n", "\n");
    }
}
