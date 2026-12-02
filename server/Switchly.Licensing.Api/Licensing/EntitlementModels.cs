namespace Switchly.Licensing.Api.Licensing;

public sealed record ActivateDeviceRequest(
    Guid InstallationId,
    string? DeviceName);

public sealed record StartTrialRequest(
    Guid InstallationId,
    string? HardwareHash,
    string? DeviceName);

public sealed record DeactivateDeviceRequest(
    Guid InstallationId);

public sealed record DeviceActivationInfo(
    Guid Id,
    string? DeviceName,
    bool IsCurrent,
    long LastSeenAt,
    bool IsLockedPermanent = false);

public sealed record EntitlementPayload(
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

public sealed record SignedEntitlement(
    string Token,
    long ExpiresAt,
    string Plan,
    bool IsPermanent = false,
    bool IsTrial = false,
    long SubscriptionPeriodEnd = 0);

public sealed class EntitlementSigningOptions
{
    public string PrivateKeyPem { get; set; } = string.Empty;
    public string PrivateKeyPath { get; set; } = string.Empty;
}
