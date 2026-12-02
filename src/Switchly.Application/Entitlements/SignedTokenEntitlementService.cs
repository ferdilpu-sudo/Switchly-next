using Switchly.Domain.Entitlements;

namespace Switchly.Application.Entitlements;

/// <summary>
/// Offline-first entitlement engine integrated with live <c>Switchly.Licensing.Api</c> (D16, D19, REQ-012, REQ-013):
/// - Free tier (no account required): up to 5 active profiles, multi-tab &amp; pop-out windows included, 0 mandatory network calls.
/// - Trial Creator 7 Hari Gratis: 1x per email, installation, and Windows hardware via email OTP.
/// - Switchly Creator (Rp 20.000/bln, Rp 150.000/thn hingga 2 PC, atau Rp 350.000 Permanen khusus 1 instalasi Windows):
///   unlimited profiles, verified locally via ECDSA P-256 SHA-256 signed token cached with DPAPI + clock-rollback guard.
/// - Non-destructive graceful downgrade: profiles above the Free quota are never deleted.
/// </summary>
public sealed class SignedTokenEntitlementService : IFeatureEntitlementService
{
    public const int DefaultFreeMaxProfiles = 5;
    private const long FutureClockSkewAllowanceSeconds = 300;
    private static readonly TimeSpan ClockRollbackTolerance = TimeSpan.FromMinutes(5);

    private readonly ILicenseStore _licenseStore;
    private readonly ILicenseTokenVerifier _tokenVerifier;
    private readonly IDeviceFingerprintProvider _deviceFingerprintProvider;
    private readonly TimeProvider _timeProvider;
    private readonly int _freeMaxProfiles;

    public SignedTokenEntitlementService(
        ILicenseStore licenseStore,
        ILicenseTokenVerifier tokenVerifier,
        IDeviceFingerprintProvider deviceFingerprintProvider,
        TimeProvider? timeProvider = null,
        int freeMaxProfiles = DefaultFreeMaxProfiles)
    {
        if (freeMaxProfiles <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(freeMaxProfiles));
        }

        _licenseStore = licenseStore;
        _tokenVerifier = tokenVerifier;
        _deviceFingerprintProvider = deviceFingerprintProvider;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _freeMaxProfiles = freeMaxProfiles;
    }

    public EntitlementSnapshot GetCurrentEntitlement()
    {
        var now = _timeProvider.GetUtcNow();
        var nowUnix = now.ToUnixTimeSeconds();
        var stored = _licenseStore.Load();
        if (stored is null || string.IsNullOrWhiteSpace(stored.SignedToken))
        {
            return CreateFreeSnapshot();
        }

        if (!_tokenVerifier.TryVerify(stored.SignedToken, out var payload) || payload is null)
        {
            return CreateFreeSnapshot();
        }

        var localInstallationHash = _deviceFingerprintProvider.GetDeviceHash();
        if (!string.Equals(payload.InstallationHash, localInstallationHash, StringComparison.OrdinalIgnoreCase))
        {
            return CreateFreeSnapshot();
        }

        // Guard against future-issued tokens and manual system clock rollback to extend offline tokens (SEC-06).
        if (payload.IssuedAt > nowUnix + FutureClockSkewAllowanceSeconds
            || now + ClockRollbackTolerance < stored.LastObservedUtc)
        {
            return CreateFreeSnapshot();
        }

        if (payload.ExpiresAt <= nowUnix)
        {
            return CreateFreeSnapshot(needsOnlineRefresh: true);
        }

        // Ratchet LastObservedUtc forward periodically so offline clock rollbacks are detected.
        if (now - stored.LastObservedUtc >= TimeSpan.FromMinutes(15))
        {
            try
            {
                _licenseStore.Save(stored with { LastObservedUtc = now });
            }
            catch
            {
            }
        }

        var tokenExpiresAtUtc = DateTimeOffset.FromUnixTimeSeconds(payload.ExpiresAt);
        var periodEndUtc = payload.SubscriptionPeriodEnd > 0
            ? DateTimeOffset.FromUnixTimeSeconds(payload.SubscriptionPeriodEnd)
            : tokenExpiresAtUtc;

        if (payload.IsTrial)
        {
            var remainingDays = Math.Max(1, (int)Math.Ceiling((periodEndUtc - now).TotalDays));
            return new EntitlementSnapshot(
                ActiveTier: SubscriptionTier.TrialPro,
                RequiresAccount: true,
                MaxProfiles: null,
                IsOfflineReady: true,
                DisplayBadge: $"Trial Creator ({remainingDays} Hari)",
                ExpiresAtUtc: periodEndUtc,
                UpdatesUntilUtc: periodEndUtc,
                NeedsOnlineRefresh: false);
        }

        if (payload.IsPermanent)
        {
            return new EntitlementSnapshot(
                ActiveTier: SubscriptionTier.ProPerpetual,
                RequiresAccount: true,
                MaxProfiles: null,
                IsOfflineReady: true,
                DisplayBadge: "Creator Permanen",
                ExpiresAtUtc: null,
                UpdatesUntilUtc: null,
                NeedsOnlineRefresh: false);
        }

        var needsRefresh = tokenExpiresAtUtc - now <= TimeSpan.FromDays(2);

        return new EntitlementSnapshot(
            ActiveTier: SubscriptionTier.ProSubscription,
            RequiresAccount: true,
            MaxProfiles: null,
            IsOfflineReady: true,
            DisplayBadge: "Switchly Creator",
            ExpiresAtUtc: periodEndUtc,
            UpdatesUntilUtc: periodEndUtc,
            NeedsOnlineRefresh: needsRefresh);
    }

    public FeatureEntitlementDecision Evaluate(FeatureGateKey feature)
    {
        var snapshot = GetCurrentEntitlement();

        return feature switch
        {
            FeatureGateKey.ProfileManagement
                or FeatureGateKey.MultiWindowAndTabs
                or FeatureGateKey.BrowserImport
                or FeatureGateKey.PasswordVault
                or FeatureGateKey.ManualEncryptedBackup =>
                new FeatureEntitlementDecision(true, snapshot.ActiveTier),

            FeatureGateKey.ScheduledBackup =>
                new FeatureEntitlementDecision(
                    false,
                    snapshot.ActiveTier,
                    "Backup terjadwal otomatis belum diaktifkan pada versi ini (keputusan D2)."),

            FeatureGateKey.OptionalExtensions =>
                new FeatureEntitlementDecision(
                    false,
                    snapshot.ActiveTier,
                    "Dukungan ekstensi bersifat opsional dan ditunda (M-005)."),

            _ => new FeatureEntitlementDecision(
                false,
                snapshot.ActiveTier,
                "Fitur belum tersedia."),
        };
    }

    public FeatureEntitlementDecision CanCreateProfile(int currentActiveProfileCount)
    {
        if (currentActiveProfileCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(currentActiveProfileCount));
        }

        var snapshot = GetCurrentEntitlement();
        if (snapshot.MaxProfiles is null || currentActiveProfileCount < snapshot.MaxProfiles.Value)
        {
            return new FeatureEntitlementDecision(true, snapshot.ActiveTier);
        }

        return new FeatureEntitlementDecision(
            false,
            snapshot.ActiveTier,
            $"Paket Free mendukung hingga {snapshot.MaxProfiles.Value} profil aktif tanpa login. Masuk akun untuk klaim Trial Creator 7 Hari Gratis atau upgrade ke Switchly Creator (Rp 20.000/bln, Rp 150.000/thn, atau Rp 350.000 Permanen) untuk profil tanpa batas.");
    }

    public FeatureEntitlementDecision CanOpenProfile(Guid profileId, IReadOnlyList<Guid> orderedActiveProfileIds)
    {
        ArgumentNullException.ThrowIfNull(orderedActiveProfileIds);

        var snapshot = GetCurrentEntitlement();
        if (snapshot.MaxProfiles is null)
        {
            return new FeatureEntitlementDecision(true, snapshot.ActiveTier);
        }

        var maxAllowed = snapshot.MaxProfiles.Value;
        var index = -1;
        for (var i = 0; i < orderedActiveProfileIds.Count; i++)
        {
            if (orderedActiveProfileIds[i] == profileId)
            {
                index = i;
                break;
            }
        }

        if (index < 0 || index < maxAllowed)
        {
            return new FeatureEntitlementDecision(true, snapshot.ActiveTier);
        }

        return new FeatureEntitlementDecision(
            false,
            snapshot.ActiveTier,
            $"Profil ini melebihi batas {maxAllowed} profil pada paket Free. Data profil tetap aman — masuk ke akun Switchly Creator atau arsipkan profil lain untuk membukanya.");
    }

    private EntitlementSnapshot CreateFreeSnapshot(bool needsOnlineRefresh = false) =>
        new(
            ActiveTier: SubscriptionTier.Free,
            RequiresAccount: false,
            MaxProfiles: _freeMaxProfiles,
            IsOfflineReady: true,
            DisplayBadge: $"Free (Maks. {_freeMaxProfiles} Profil)",
            NeedsOnlineRefresh: needsOnlineRefresh);
}
