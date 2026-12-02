namespace Switchly.Domain.Entitlements;

public enum SubscriptionTier
{
    FreeBeta = 0,
    Pro = 1,
    Free = 2,
    TrialPro = 3,
    ProSubscription = 4,
    ProPerpetual = 5,
}

public enum FeatureGateKey
{
    ProfileManagement = 0,
    MultiWindowAndTabs = 1,
    BrowserImport = 2,
    PasswordVault = 3,
    ManualEncryptedBackup = 4,
    ScheduledBackup = 5,
    OptionalExtensions = 6,
}

public sealed record FeatureEntitlementDecision(
    bool IsAllowed,
    SubscriptionTier ActiveTier,
    string? Reason = null);

public sealed record EntitlementSnapshot(
    SubscriptionTier ActiveTier,
    bool RequiresAccount,
    int? MaxProfiles,
    bool IsOfflineReady,
    string DisplayBadge,
    DateTimeOffset? ExpiresAtUtc = null,
    DateTimeOffset? UpdatesUntilUtc = null,
    bool NeedsOnlineRefresh = false);

/// <summary>
/// Signed ECDSA P-256 entitlement payload issued by the production Switchly.Licensing.Api
/// (<c>https://api.switchly.site</c>). Property names intentionally use default PascalCase JSON
/// serialization to match <c>EntitlementSigner.Sign</c> byte-for-byte.
/// </summary>
public sealed record SignedLicensePayload(
    int Version,
    Guid Subject,
    string Plan,
    string InstallationHash,
    long IssuedAt,
    long ExpiresAt,
    int MaxAccountProfiles = int.MaxValue,
    int MaxServicesWithAccounts = int.MaxValue,
    int MaxWorkspaceTabs = int.MaxValue,
    bool AllowSecondaryWindows = true,
    bool AllowCustomServices = true,
    bool IsPermanent = false,
    bool IsTrial = false,
    long SubscriptionPeriodEnd = 0);

public sealed record StoredLicenseState(
    string SignedToken,
    string? SessionToken,
    string? AccountEmail,
    DateTimeOffset LastObservedUtc);
