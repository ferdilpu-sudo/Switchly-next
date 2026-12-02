using System.Security.Cryptography;
using System.Text;

namespace Switchly.Licensing.Api.Billing;

public static class MidtransSignatureVerifier
{
    public static bool Verify(
        MidtransNotification notification,
        string serverKey)
    {
        if (string.IsNullOrWhiteSpace(serverKey)
            || string.IsNullOrWhiteSpace(notification.OrderId)
            || string.IsNullOrWhiteSpace(notification.StatusCode)
            || string.IsNullOrWhiteSpace(notification.GrossAmount)
            || string.IsNullOrWhiteSpace(notification.TransactionId)
            || string.IsNullOrWhiteSpace(notification.TransactionStatus)
            || string.IsNullOrWhiteSpace(notification.SignatureKey))
        {
            return false;
        }

        try
        {
            var input = string.Concat(
                notification.OrderId,
                notification.StatusCode,
                notification.GrossAmount,
                serverKey);
            var expected = SHA512.HashData(
                Encoding.UTF8.GetBytes(input));
            var actual = Convert.FromHexString(
                notification.SignatureKey.Trim());
            return expected.Length == actual.Length
                && CryptographicOperations.FixedTimeEquals(expected, actual);
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
