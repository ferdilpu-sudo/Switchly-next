using System.Net;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Switchly.Licensing.Api.Accounts;
using Switchly.Licensing.Api.Auth;
using Switchly.Licensing.Api.Billing;
using Switchly.Licensing.Api.Data;
using Switchly.Licensing.Api.Licensing;
using Switchly.Licensing.Api.Privacy;
using Switchly.Licensing.Api.Production;
using Switchly.Licensing.Api.Retention;
using Switchly.Licensing.Api.Security;

var builder = WebApplication.CreateBuilder(args);

if (builder.Environment.IsDevelopment()
    && string.IsNullOrWhiteSpace(builder.Configuration["Auth:CodePepper"]))
{
    builder.Configuration["Auth:CodePepper"] = Hashing.RandomToken();
}

ProductionConfiguration.Validate(builder.Configuration, builder.Environment);

builder.Services.Configure<AuthOptions>(
    builder.Configuration.GetSection("Auth"));
builder.Services.Configure<AuthEmailOptions>(
    builder.Configuration.GetSection("Email"));
builder.Services.Configure<MidtransOptions>(
    builder.Configuration.GetSection("Midtrans"));
builder.Services.Configure<EntitlementSigningOptions>(
    builder.Configuration.GetSection("EntitlementSigning"));

var configuredDbPath = builder.Configuration["Database:Path"]
    ?? Path.Combine("data", "switchly-licensing.db");
var dbPath = Path.IsPathRooted(configuredDbPath)
    ? configuredDbPath
    : Path.Combine(builder.Environment.ContentRootPath, configuredDbPath);
Directory.CreateDirectory(Path.GetDirectoryName(dbPath)!);

var connectionString =
    $"Data Source={dbPath};Pooling=True;Foreign Keys=True;Default Timeout=5";
builder.Services.AddDbContext<LicensingDbContext>(options =>
    options.UseSqlite(connectionString));
builder.Services.AddScoped<AuthService>();
builder.Services.AddScoped<AccountDeletionService>();
builder.Services.AddScoped<DataRetentionService>();
builder.Services.AddHostedService<DataRetentionHostedService>();
builder.Services.AddScoped<BillingService>();
builder.Services.AddScoped<SubscriptionMutationService>();
builder.Services.AddScoped<EntitlementService>();
builder.Services.AddScoped<DeviceManagementService>();
builder.Services.AddSingleton<KeyedOperationGate<string>>();
builder.Services.AddSingleton<KeyedOperationGate<Guid>>();
builder.Services.AddSingleton<EntitlementSigner>();
builder.Services.AddHttpClient<IAuthCodeSender, ResendAuthCodeSender>(client =>
{
    client.BaseAddress = new Uri("https://api.resend.com/");
    client.Timeout = TimeSpan.FromSeconds(10);
    client.DefaultRequestHeaders.UserAgent.ParseAdd("Switchly-Licensing/1.0");
});
builder.Services.AddHttpClient<MidtransClient>(client =>
    client.Timeout = TimeSpan.FromSeconds(20));

builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders =
        ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.ForwardLimit = 1;

    // Only the loopback Nginx reverse proxy may assert forwarded client
    // information. Nginx restores the visitor address from Cloudflare first.
    options.KnownIPNetworks.Clear();
    options.KnownProxies.Clear();
    options.KnownProxies.Add(IPAddress.Loopback);
    options.KnownProxies.Add(IPAddress.IPv6Loopback);
});

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    AddIpFixedWindow(options, "auth-request", 5, TimeSpan.FromMinutes(10));
    AddIpFixedWindow(options, "auth-verify", 15, TimeSpan.FromMinutes(10));
    AddIpFixedWindow(options, "auth-session", 60, TimeSpan.FromMinutes(10));
    AddIpFixedWindow(options, "billing", 10, TimeSpan.FromMinutes(10));
    AddIpFixedWindow(options, "midtrans-webhook", 120, TimeSpan.FromMinutes(1));
    AddIpFixedWindow(options, "licensing", 120, TimeSpan.FromMinutes(10));
    AddIpFixedWindow(options, "account-sensitive", 3, TimeSpan.FromMinutes(10));
});

var app = builder.Build();
app.UseForwardedHeaders();
app.UseRateLimiter();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<LicensingDbContext>();
    await db.Database.MigrateAsync();
    await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;");

    // Fail startup if the production entitlement key is missing, unreadable,
    // or invalid instead of discovering it on the first Creator request.
    var signer = scope.ServiceProvider.GetRequiredService<EntitlementSigner>();
    _ = signer.ExportPublicKeyPem();
}

app.MapGet("/health", () => Results.Ok(new
{
    status = "ok",
    service = "switchly-licensing"
}));
app.MapGet("/health/live", () => Results.Ok(new
{
    status = "ok",
    service = "switchly-licensing"
}));
app.MapGet("/health/ready", async (
    LicensingDbContext db,
    CancellationToken cancellationToken) =>
{
    var ready = await db.Database.CanConnectAsync(cancellationToken);
    return ready
        ? Results.Ok(new
        {
            status = "ready",
            service = "switchly-licensing",
            entitlement_signing = "ready"
        })
        : Results.Json(
            new
            {
                status = "not_ready",
                service = "switchly-licensing",
                entitlement_signing = "ready"
            },
            statusCode: StatusCodes.Status503ServiceUnavailable);
});
app.MapGet("/health/commerce", (
    IOptions<MidtransOptions> options) =>
{
    var ready = ProductionReadiness.IsCommerceReady(options.Value);
    return ready
        ? Results.Ok(new
        {
            status = "ready",
            service = "switchly-licensing",
            provider = "midtrans",
            production = true
        })
        : Results.Json(
            new
            {
                status = "not_ready",
                service = "switchly-licensing",
                provider = "midtrans",
                production = options.Value.UseProduction
            },
            statusCode: StatusCodes.Status503ServiceUnavailable);
});
app.MapPrivacyEndpoints();
app.MapAuthEndpoints();
app.MapAccountEndpoints();
app.MapBillingEndpoints();
app.MapLicensingEndpoints();

await app.RunAsync();

static void AddIpFixedWindow(
    RateLimiterOptions options,
    string policyName,
    int permitLimit,
    TimeSpan window)
{
    options.AddPolicy(policyName, context =>
        RateLimitPartition.GetFixedWindowLimiter(
            GetRateLimitPartitionKey(context.Connection.RemoteIpAddress),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = permitLimit,
                Window = window,
                QueueLimit = 0,
                AutoReplenishment = true
            }));
}

static string GetRateLimitPartitionKey(IPAddress? address)
{
    if (address is null)
    {
        return "unknown";
    }

    if (address.IsIPv4MappedToIPv6)
    {
        return address.MapToIPv4().ToString();
    }

    if (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)
    {
        var bytes = address.GetAddressBytes();
        Array.Clear(bytes, 8, 8); // Normalize IPv6 clients to their /64 prefix to prevent /128 rotation bypass.
        return $"{new IPAddress(bytes)}/64";
    }

    return address.ToString();
}

public partial class Program
{
}
