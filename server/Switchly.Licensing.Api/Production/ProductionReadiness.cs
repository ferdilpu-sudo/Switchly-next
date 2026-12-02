using Switchly.Licensing.Api.Billing;

namespace Switchly.Licensing.Api.Production;

public static class ProductionReadiness
{
    public static bool IsCommerceReady(MidtransOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        return options.Enabled
            && options.UseProduction
            && !string.IsNullOrWhiteSpace(options.ServerKey)
            && options.ServerKey.Trim().Length >= 10
            && IsHttps(options.FinishUrl)
            && IsHttps(options.NotificationUrl);
    }

    private static bool IsHttps(string? value) =>
        Uri.TryCreate(
            value?.Trim(),
            UriKind.Absolute,
            out var uri)
        && uri.Scheme == Uri.UriSchemeHttps;
}
