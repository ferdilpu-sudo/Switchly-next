using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Switchly.Core.Licensing;

public sealed record SignedEntitlementPayload(
    int Version,
    Guid Subject,
    string Plan,
    string InstallationHash,
    long IssuedAt,
    long ExpiresAt,
    int MaxAccountProfiles,
    int MaxServicesWithAccounts,
    int MaxWorkspaceTabs,
    bool AllowSecondaryWindows,
    bool AllowCustomServices,
    bool IsPermanent = false,
    bool IsTrial = false,
    long SubscriptionPeriodEnd = 0);

public static class SignedEntitlementVerifier
{
    public static bool TryVerifyCreator(
        string token,
        string publicKeyPem,
        Guid installationId,
        long nowUnixSeconds,
        out SignedEntitlementPayload? payload)
    {
        payload = null;
        if (string.IsNullOrWhiteSpace(token)
            || string.IsNullOrWhiteSpace(publicKeyPem)
            || installationId == Guid.Empty)
        {
            return false;
        }

        var parts = token.Split('.');
        if (parts.Length != 2)
            return false;

        try
        {
            var json = Base64UrlDecode(parts[0]);
            var signature = Base64UrlDecode(parts[1]);
            using var verifier = ECDsa.Create();
            verifier.ImportFromPem(publicKeyPem);
            if (!verifier.VerifyData(json, signature, HashAlgorithmName.SHA256))
                return false;

            var candidate = JsonSerializer.Deserialize<SignedEntitlementPayload>(json);
            if (!IsValidPayload(candidate, installationId, nowUnixSeconds))
                return false;

            payload = candidate;
            return true;
        }
        catch (Exception ex) when (
            ex is FormatException
                or CryptographicException
                or JsonException
                or ArgumentException)
        {
            return false;
        }
    }

    private static bool IsValidPayload(
        SignedEntitlementPayload? payload,
        Guid installationId,
        long nowUnixSeconds)
    {
        if (payload is null
            || payload.Version != 1
            || !string.Equals(payload.Plan, "Creator", StringComparison.Ordinal)
            || payload.IssuedAt > nowUnixSeconds + 300
            || payload.ExpiresAt <= nowUnixSeconds
            || payload.ExpiresAt <= payload.IssuedAt)
        {
            return false;
        }

        var expectedHash = Convert.ToHexString(
                SHA256.HashData(
                    Encoding.UTF8.GetBytes(installationId.ToString("D"))))
            .ToLowerInvariant();
        if (!string.Equals(
                payload.InstallationHash,
                expectedHash,
                StringComparison.Ordinal))
        {
            return false;
        }

        var creator = SwitchlyPlans.Creator;
        return payload.MaxAccountProfiles == creator.MaxAccountProfiles
            && payload.MaxServicesWithAccounts == creator.MaxServicesWithAccounts
            && payload.MaxWorkspaceTabs == creator.MaxWorkspaceTabs
            && payload.AllowSecondaryWindows == creator.AllowSecondaryWindows
            && payload.AllowCustomServices == creator.AllowCustomServices;
    }

    private static byte[] Base64UrlDecode(string value)
    {
        var normalized = value.Replace('-', '+').Replace('_', '/');
        normalized += new string('=', (4 - normalized.Length % 4) % 4);
        return Convert.FromBase64String(normalized);
    }
}
