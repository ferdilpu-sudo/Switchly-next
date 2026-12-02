namespace Switchly.Licensing.Api.Production;

internal static class ProductionConfiguration
{
    internal static void Validate(
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        if (environment.IsDevelopment())
            return;

        Require(configuration, "Auth:CodePepper", minimumLength: 32);
        Require(configuration, "Email:ApiKey", minimumLength: 10);
        Require(configuration, "Email:FromAddress", minimumLength: 3);

        var databasePath = Require(
            configuration,
            "Database:Path",
            minimumLength: 1);
        if (!Path.IsPathRooted(databasePath))
        {
            throw new InvalidOperationException(
                "Database:Path must be absolute outside Development.");
        }

        ValidateSigningKey(configuration);
        ValidateProductionBilling(configuration);

        var allowedHosts = Require(configuration, "AllowedHosts", minimumLength: 3);
        if (allowedHosts == "*")
        {
            throw new InvalidOperationException(
                "AllowedHosts must be restricted outside Development.");
        }
    }

    private static void ValidateProductionBilling(
        IConfiguration configuration)
    {
        var enabled = bool.TryParse(
                configuration["Midtrans:Enabled"],
                out var parsedEnabled)
            && parsedEnabled;
        if (!enabled)
            return;

        Require(configuration, "Midtrans:ServerKey", minimumLength: 10);
        RequireHttps(configuration, "Midtrans:NotificationUrl");
        RequireHttps(configuration, "Midtrans:FinishUrl");

        var useProduction = bool.TryParse(
                configuration["Midtrans:UseProduction"],
                out var parsedProduction)
            && parsedProduction;
        if (!useProduction)
        {
            throw new InvalidOperationException(
                "Midtrans:Enabled requires Midtrans:UseProduction=true outside Development.");
        }
    }

    private static void ValidateSigningKey(IConfiguration configuration)
    {
        var pem = configuration["EntitlementSigning:PrivateKeyPem"];
        var path = configuration["EntitlementSigning:PrivateKeyPath"];
        if (string.IsNullOrWhiteSpace(pem) && string.IsNullOrWhiteSpace(path))
        {
            throw new InvalidOperationException(
                "A persistent entitlement signing key is required.");
        }

        if (!string.IsNullOrWhiteSpace(path) && !Path.IsPathRooted(path.Trim()))
        {
            throw new InvalidOperationException(
                "EntitlementSigning:PrivateKeyPath must be absolute.");
        }
    }

    private static void RequireHttps(IConfiguration configuration, string key)
    {
        var value = Require(configuration, key, minimumLength: 8);
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps)
        {
            throw new InvalidOperationException(
                $"Production configuration '{key}' must use HTTPS.");
        }
    }

    private static string Require(
        IConfiguration configuration,
        string key,
        int minimumLength)
    {
        var value = configuration[key];
        if (string.IsNullOrWhiteSpace(value)
            || value.Trim().Length < minimumLength)
        {
            throw new InvalidOperationException(
                $"Production configuration '{key}' is required.");
        }

        return value.Trim();
    }
}
