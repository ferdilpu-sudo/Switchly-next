using System.Security.Cryptography;
using System.Text;

namespace Switchly.Licensing.Api.Security;

public static class Hashing
{
    public static string Sha256Hex(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        return Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(value)))
            .ToLowerInvariant();
    }

    public static string HmacSha256Hex(string secret, string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(secret);
        ArgumentException.ThrowIfNullOrWhiteSpace(value);

        using var hmac = new HMACSHA256(
            Encoding.UTF8.GetBytes(secret));
        return Convert.ToHexString(
            hmac.ComputeHash(Encoding.UTF8.GetBytes(value)))
            .ToLowerInvariant();
    }

    public static string RandomToken(int byteCount = 32)
    {
        if (byteCount < 16)
            throw new ArgumentOutOfRangeException(nameof(byteCount));

        return Base64UrlEncode(
            RandomNumberGenerator.GetBytes(byteCount));
    }

    public static string Base64UrlEncode(ReadOnlySpan<byte> bytes) =>
        Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

    public static byte[] Base64UrlDecode(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        var normalized = value.Replace('-', '+').Replace('_', '/');
        normalized += new string('=', (4 - normalized.Length % 4) % 4);
        return Convert.FromBase64String(normalized);
    }
}
