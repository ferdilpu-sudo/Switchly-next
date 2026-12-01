using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Switchly.Application.Entitlements;
using Switchly.Domain.Entitlements;

namespace Switchly.Infrastructure.Entitlements;

/// <summary>
/// Offline ECDSA P-256 SHA-256 signature verifier matching the live <c>Switchly.Licensing.Api</c>
/// (<c>https://api.switchly.site</c>, <c>EntitlementSigner</c> / <c>SignedEntitlementVerifier</c>).
/// </summary>
public sealed class EcdsaLicenseTokenVerifier : ILicenseTokenVerifier
{
    private readonly string _publicKeyPem;

    public EcdsaLicenseTokenVerifier(string publicKeyBase64OrPem)
    {
        if (string.IsNullOrWhiteSpace(publicKeyBase64OrPem))
        {
            throw new ArgumentException("ECDSA P-256 public key must not be empty.", nameof(publicKeyBase64OrPem));
        }

        var trimmed = publicKeyBase64OrPem.Trim();
        var pem = trimmed.StartsWith("-----BEGIN", StringComparison.Ordinal)
            ? trimmed
            : Encoding.UTF8.GetString(Convert.FromBase64String(trimmed));

        using var key = ECDsa.Create();
        key.ImportFromPem(pem);
        _publicKeyPem = pem;
    }

    public bool TryVerify(string signedToken, out SignedLicensePayload? payload)
    {
        payload = null;
        if (string.IsNullOrWhiteSpace(signedToken))
        {
            return false;
        }

        var parts = signedToken.Split('.');
        if (parts.Length != 2)
        {
            return false;
        }

        if (!TryBase64UrlDecode(parts[0], out var jsonBytes)
            || !TryBase64UrlDecode(parts[1], out var signatureBytes))
        {
            return false;
        }

        try
        {
            using var verifier = ECDsa.Create();
            verifier.ImportFromPem(_publicKeyPem);
            if (!verifier.VerifyData(jsonBytes, signatureBytes, HashAlgorithmName.SHA256))
            {
                return false;
            }

            var candidate = JsonSerializer.Deserialize<SignedLicensePayload>(jsonBytes);
            if (candidate is null
                || candidate.Version != 1
                || !string.Equals(candidate.Plan, "Creator", StringComparison.OrdinalIgnoreCase)
                || candidate.ExpiresAt <= candidate.IssuedAt
                || string.IsNullOrWhiteSpace(candidate.InstallationHash))
            {
                return false;
            }

            payload = candidate;
            return true;
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException or ArgumentException)
        {
            return false;
        }
    }

    private static bool TryBase64UrlDecode(string input, out byte[] bytes)
    {
        bytes = Array.Empty<byte>();
        var padded = input.Replace('-', '+').Replace('_', '/');
        switch (padded.Length % 4)
        {
            case 2: padded += "=="; break;
            case 3: padded += "="; break;
            case 1: return false;
        }

        try
        {
            bytes = Convert.FromBase64String(padded);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
