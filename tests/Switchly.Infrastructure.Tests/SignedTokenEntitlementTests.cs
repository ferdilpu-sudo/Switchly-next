using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Switchly.Application.Entitlements;
using Switchly.Domain.Entitlements;
using Switchly.Infrastructure.Entitlements;
using Switchly.Infrastructure.Security;

namespace Switchly.Infrastructure.Tests;

public sealed class SignedTokenEntitlementTests : IDisposable
{
    private readonly string _tempDir;
    private readonly ECDsa _ecdsaKey;
    private readonly EcdsaLicenseTokenVerifier _verifier;
    private readonly Guid _installationId = Guid.Parse("11111111-2222-3333-4444-555555555555");
    private readonly string _installationHash;

    public SignedTokenEntitlementTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"switchly-ent-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);

        _ecdsaKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var pubPemB64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(_ecdsaKey.ExportSubjectPublicKeyInfoPem()));
        _verifier = new EcdsaLicenseTokenVerifier(pubPemB64);
        _installationHash = WindowsDeviceFingerprintProvider.ComputeInstallationHash(_installationId);
    }

    public void Dispose()
    {
        _ecdsaKey.Dispose();
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
            // Best-effort temp cleanup.
        }
    }

    [Fact]
    public void EmbeddedProductionPublicKey_LoadsAndMatchesPinnedSha256Fingerprint()
    {
        var config = HttpLicenseApiClient.LoadConfigFromDiskOrEnvironment(_tempDir);
        Assert.True(config.IsConfigured);

        var pemBytes = Convert.FromBase64String(HttpLicenseApiClient.EmbeddedPublicKeyBase64);
        var fingerprint = Convert.ToHexString(SHA256.HashData(pemBytes)).ToUpperInvariant();
        Assert.Equal("DC9E5634D92538F338D0058CDFBA39D8221CD073FCB910B1565BE9966FE1A782", fingerprint);

        var prodVerifier = new EcdsaLicenseTokenVerifier(HttpLicenseApiClient.EmbeddedPublicKeyBase64);
        Assert.False(prodVerifier.TryVerify("invalid.token", out _));
    }

    [Fact]
    public void FreeTier_NoToken_AllowsFiveProfilesAndGracefullyLocksSixth()
    {
        var store = new InMemoryLicenseStore();
        var fp = new FixedFingerprintProvider(_installationId);
        var clock = new FixedTimeProvider(new DateTimeOffset(2026, 12, 1, 6, 0, 0, TimeSpan.Zero));
        var svc = new SignedTokenEntitlementService(store, _verifier, fp, clock);

        var snapshot = svc.GetCurrentEntitlement();
        Assert.Equal(SubscriptionTier.Free, snapshot.ActiveTier);
        Assert.False(snapshot.RequiresAccount);
        Assert.Equal(5, snapshot.MaxProfiles);
        Assert.True(snapshot.IsOfflineReady);

        Assert.True(svc.CanCreateProfile(4).IsAllowed);
        Assert.False(svc.CanCreateProfile(5).IsAllowed);

        var profiles = Enumerable.Range(0, 6).Select(_ => Guid.NewGuid()).ToList();
        Assert.True(svc.CanOpenProfile(profiles[0], profiles).IsAllowed);
        Assert.True(svc.CanOpenProfile(profiles[4], profiles).IsAllowed);
        Assert.False(svc.CanOpenProfile(profiles[5], profiles).IsAllowed);
    }

    [Fact]
    public void CreatorPlan_ValidEcdsaToken_AllowsUnlimitedProfiles_AndDowngradesAfterExpiry()
    {
        var now = new DateTimeOffset(2026, 12, 1, 6, 0, 0, TimeSpan.Zero);
        var issuedUnix = now.ToUnixTimeSeconds();
        var expiresUnix = now.AddDays(7).ToUnixTimeSeconds();
        var payload = new SignedLicensePayload(
            Version: 1,
            Subject: Guid.NewGuid(),
            Plan: "Creator",
            InstallationHash: _installationHash,
            IssuedAt: issuedUnix,
            ExpiresAt: expiresUnix);

        var store = new InMemoryLicenseStore();
        store.Save(new StoredLicenseState(Sign(payload), "sess", "creator@switchly.site", now));

        var clock = new FixedTimeProvider(now.AddDays(2));
        var svc = new SignedTokenEntitlementService(store, _verifier, new FixedFingerprintProvider(_installationId), clock);

        var active = svc.GetCurrentEntitlement();
        Assert.Equal(SubscriptionTier.ProSubscription, active.ActiveTier);
        Assert.Null(active.MaxProfiles);
        Assert.Equal("Switchly Creator", active.DisplayBadge);
        Assert.True(svc.CanCreateProfile(50).IsAllowed);

        // Day 8 -> 7-day offline token expired -> graceful downgrade to Free (5 profiles) with NeedsOnlineRefresh
        clock.CurrentUtc = now.AddDays(7).AddMinutes(1);
        var expired = svc.GetCurrentEntitlement();
        Assert.Equal(SubscriptionTier.Free, expired.ActiveTier);
        Assert.Equal(5, expired.MaxProfiles);
        Assert.True(expired.NeedsOnlineRefresh);
    }

    [Fact]
    public void CreatorPlan_RespectsClockRollbackGuard()
    {
        var now = new DateTimeOffset(2026, 12, 1, 6, 0, 0, TimeSpan.Zero);
        var payload = new SignedLicensePayload(
            Version: 1,
            Subject: Guid.NewGuid(),
            Plan: "Creator",
            InstallationHash: _installationHash,
            IssuedAt: now.ToUnixTimeSeconds(),
            ExpiresAt: now.AddDays(7).ToUnixTimeSeconds());

        var store = new InMemoryLicenseStore();
        store.Save(new StoredLicenseState(Sign(payload), "sess", "pro@example.com", now.AddDays(4)));

        var clock = new FixedTimeProvider(now.AddDays(6));
        var svc = new SignedTokenEntitlementService(store, _verifier, new FixedFingerprintProvider(_installationId), clock);

        var nearExpiry = svc.GetCurrentEntitlement();
        Assert.Equal(SubscriptionTier.ProSubscription, nearExpiry.ActiveTier);
        Assert.True(nearExpiry.NeedsOnlineRefresh);

        // Clock rolled back before LastObservedUtc -> fails closed to Free
        clock.CurrentUtc = now.AddDays(1);
        Assert.Equal(SubscriptionTier.Free, svc.GetCurrentEntitlement().ActiveTier);
    }

    [Fact]
    public void TamperedTokenOrWrongInstallationId_FailsClosedToFree()
    {
        var now = new DateTimeOffset(2026, 12, 1, 6, 0, 0, TimeSpan.Zero);
        var payload = new SignedLicensePayload(
            Version: 1,
            Subject: Guid.NewGuid(),
            Plan: "Creator",
            InstallationHash: _installationHash,
            IssuedAt: now.ToUnixTimeSeconds(),
            ExpiresAt: now.AddDays(7).ToUnixTimeSeconds());

        var validToken = Sign(payload);
        var store = new InMemoryLicenseStore();
        var clock = new FixedTimeProvider(now);

        // Wrong PC installationId -> Free
        store.Save(new StoredLicenseState(validToken, "sess", "a@b.com", now));
        var wrongDeviceSvc = new SignedTokenEntitlementService(store, _verifier, new FixedFingerprintProvider(Guid.NewGuid()), clock);
        Assert.Equal(SubscriptionTier.Free, wrongDeviceSvc.GetCurrentEntitlement().ActiveTier);

        // Tampered token -> Free
        var tampered = (validToken[0] == 'A' ? 'B' : 'A') + validToken[1..];
        store.Save(new StoredLicenseState(tampered, "sess", "a@b.com", now));
        var tamperedSvc = new SignedTokenEntitlementService(store, _verifier, new FixedFingerprintProvider(_installationId), clock);
        Assert.Equal(SubscriptionTier.Free, tamperedSvc.GetCurrentEntitlement().ActiveTier);

        // Matching installationId + valid ECDSA token -> Switchly Creator
        store.Save(new StoredLicenseState(validToken, "sess", "a@b.com", now));
        var okSvc = new SignedTokenEntitlementService(store, _verifier, new FixedFingerprintProvider(_installationId), clock);
        Assert.Equal(SubscriptionTier.ProSubscription, okSvc.GetCurrentEntitlement().ActiveTier);
    }

    [Fact]
    public void TrialAndPermanentTokens_ResolveExpectedTiersAndBadges()
    {
        var now = new DateTimeOffset(2026, 12, 1, 6, 0, 0, TimeSpan.Zero);
        var store = new InMemoryLicenseStore();
        var clock = new FixedTimeProvider(now.AddDays(2));
        var fp = new FixedFingerprintProvider(_installationId);
        var svc = new SignedTokenEntitlementService(store, _verifier, fp, clock);

        // 7-day Trial token (2 days elapsed -> 5 days remaining)
        var trialPayload = new SignedLicensePayload(
            Version: 1,
            Subject: Guid.NewGuid(),
            Plan: "Creator",
            InstallationHash: _installationHash,
            IssuedAt: now.ToUnixTimeSeconds(),
            ExpiresAt: now.AddDays(7).ToUnixTimeSeconds(),
            IsPermanent: false,
            IsTrial: true,
            SubscriptionPeriodEnd: now.AddDays(7).ToUnixTimeSeconds());
        store.Save(new StoredLicenseState(Sign(trialPayload), "sess", "trial@switchly.site", now));

        var trialSnap = svc.GetCurrentEntitlement();
        Assert.Equal(SubscriptionTier.TrialPro, trialSnap.ActiveTier);
        Assert.Null(trialSnap.MaxProfiles);
        Assert.Equal("Trial Creator (5 Hari)", trialSnap.DisplayBadge);
        Assert.False(trialSnap.NeedsOnlineRefresh);

        // Permanent single-Windows token (Rp 350.000)
        var permPayload = new SignedLicensePayload(
            Version: 1,
            Subject: Guid.NewGuid(),
            Plan: "Creator",
            InstallationHash: _installationHash,
            IssuedAt: now.ToUnixTimeSeconds(),
            ExpiresAt: 4102444800L,
            IsPermanent: true,
            IsTrial: false,
            SubscriptionPeriodEnd: 4102444800L);
        store.Save(new StoredLicenseState(Sign(permPayload), "sess", "perm@switchly.site", now));

        var permSnap = svc.GetCurrentEntitlement();
        Assert.Equal(SubscriptionTier.ProPerpetual, permSnap.ActiveTier);
        Assert.Null(permSnap.MaxProfiles);
        Assert.Equal("Creator Permanen", permSnap.DisplayBadge);
        Assert.Null(permSnap.ExpiresAtUtc);
        Assert.False(permSnap.NeedsOnlineRefresh);
    }

    [Fact]
    public void LegacyV1DpapiMigration_ImportsInstallationIdAndTokensSeamlessly()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var v1Dir = Path.Combine(_tempDir, "LegacyV1Licensing");
        var v2Dir = Path.Combine(_tempDir, "V2Data");
        Directory.CreateDirectory(v1Dir);
        Directory.CreateDirectory(v2Dir);

        var legacyGuid = Guid.NewGuid();
        var protector = new WindowsDpapiProtector();
        File.WriteAllBytes(
            Path.Combine(v1Dir, "installation.id"),
            protector.Protect(Encoding.UTF8.GetBytes(legacyGuid.ToString("D"))));
        File.WriteAllBytes(
            Path.Combine(v1Dir, "account.token"),
            protector.Protect(Encoding.UTF8.GetBytes("v1-session-token")));
        File.WriteAllBytes(
            Path.Combine(v1Dir, "entitlement.token"),
            protector.Protect(Encoding.UTF8.GetBytes("v1-entitlement-token")));

        var fp = new WindowsDeviceFingerprintProvider(v2Dir, protector, legacyV1LicensingDir: v1Dir);
        Assert.Equal(legacyGuid, fp.GetInstallationId());
        Assert.Equal(WindowsDeviceFingerprintProvider.ComputeInstallationHash(legacyGuid), fp.GetDeviceHash());

        var store = new DpapiLicenseStore(Path.Combine(v2Dir, "license.dpapi"), protector, legacyV1LicensingDir: v1Dir);
        var migrated = store.Load();
        Assert.NotNull(migrated);
        Assert.Equal("v1-session-token", migrated!.SessionToken);
        Assert.Equal("v1-entitlement-token", migrated.SignedToken);

        // Corrupt file -> Load returns null (fail-closed)
        File.WriteAllBytes(Path.Combine(v2Dir, "license.dpapi"), [0x01, 0x02, 0x03, 0x04]);
        Assert.Null(store.Load());
    }

    private string Sign(SignedLicensePayload payload)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(payload);
        var sig = _ecdsaKey.SignData(json, HashAlgorithmName.SHA256);
        var payloadPart = Convert.ToBase64String(json).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var sigPart = Convert.ToBase64String(sig).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return $"{payloadPart}.{sigPart}";
    }

    private sealed class InMemoryLicenseStore : ILicenseStore
    {
        private StoredLicenseState? _state;
        public StoredLicenseState? Load() => _state;
        public void Save(StoredLicenseState state) => _state = state;
        public void Clear() => _state = null;
    }

    private sealed class FixedFingerprintProvider(Guid id) : IDeviceFingerprintProvider
    {
        public Guid GetInstallationId() => id;
        public string GetDeviceHash() => WindowsDeviceFingerprintProvider.ComputeInstallationHash(id);
        public string GetHardwareHash() => WindowsDeviceFingerprintProvider.ComputeInstallationHash(id);
    }

    private sealed class FixedTimeProvider(DateTimeOffset currentUtc) : TimeProvider
    {
        public DateTimeOffset CurrentUtc { get; set; } = currentUtc;
        public override DateTimeOffset GetUtcNow() => CurrentUtc;
    }
}
