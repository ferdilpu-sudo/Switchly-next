using Switchly.Domain.Entitlements;

namespace Switchly.Application.Entitlements;

public sealed record LicenseClientConfig(
    string ApiBaseUrl,
    string PublicKeyBase64,
    bool EnforceCommercialLimits)
{
    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(ApiBaseUrl)
        && !string.IsNullOrWhiteSpace(PublicKeyBase64);
}

public sealed record LicenseApiOutcome(bool Succeeded, string? Message = null);

public sealed record OtpRequestApiResult(
    bool Succeeded,
    Guid ChallengeId = default,
    string? Email = null,
    string? Message = null);

public sealed record OtpVerifyApiResult(
    bool Succeeded,
    string? Email = null,
    string? SessionToken = null,
    string? ErrorMessage = null);

public enum DeviceActivationStatus
{
    Activated = 0,
    SubscriptionRequired = 1,
    DeviceLimitReached = 2,
    Unauthorized = 3,
    Unavailable = 4,
    PermanentBoundToOtherWindows = 5,
}

public sealed record DeviceActivationApiResult(
    DeviceActivationStatus Status,
    string? EntitlementToken = null,
    DateTimeOffset? ExpiresAtUtc = null,
    string? ErrorMessage = null);

public sealed record RefreshApiResult(
    bool Succeeded,
    string? EntitlementToken = null,
    string? StatusMessage = null,
    string? ErrorMessage = null,
    bool IsUnauthorized = false,
    bool IsSubscriptionInactive = false);

public sealed record CheckoutApiResult(
    bool Succeeded,
    string? OrderId = null,
    string? CheckoutUrl = null,
    string? ErrorMessage = null);

public sealed record ActiveDeviceDto(
    Guid Id,
    string DeviceLabel,
    DateTimeOffset LastSeenUtc,
    bool IsCurrentSession,
    bool IsLockedPermanent = false);

public interface ILicenseApiClient
{
    bool IsConfigured { get; }

    Task<OtpRequestApiResult> RequestOtpAsync(string email, CancellationToken ct = default);

    Task<OtpVerifyApiResult> VerifyOtpAsync(Guid challengeId, string code, CancellationToken ct = default);

    Task<string?> GetCurrentAccountEmailAsync(string sessionToken, CancellationToken ct = default);

    Task<bool> GetTrialEligibilityAsync(string sessionToken, Guid installationId, string hardwareHash, CancellationToken ct = default);

    Task<RefreshApiResult> StartTrialAsync(string sessionToken, Guid installationId, string hardwareHash, string deviceLabel, CancellationToken ct = default);

    Task<DeviceActivationApiResult> ActivateDeviceAsync(string sessionToken, Guid installationId, string deviceLabel, CancellationToken ct = default);

    Task<RefreshApiResult> RefreshEntitlementAsync(string sessionToken, Guid installationId, CancellationToken ct = default);

    Task<CheckoutApiResult> CreateCheckoutAsync(string sessionToken, string cadence, CancellationToken ct = default);

    Task<IReadOnlyList<ActiveDeviceDto>> ListDevicesAsync(string sessionToken, Guid installationId, CancellationToken ct = default);

    Task<LicenseApiOutcome> RevokeDeviceAsync(string sessionToken, Guid deviceId, CancellationToken ct = default);

    Task LogoutAsync(string sessionToken, CancellationToken ct = default);
}

public sealed class LicenseAccountService
{
    private readonly ILicenseApiClient _apiClient;
    private readonly ILicenseStore _licenseStore;
    private readonly IDeviceFingerprintProvider _fingerprintProvider;
    private readonly IFeatureEntitlementService _entitlementService;
    private readonly ILicenseTokenVerifier? _tokenVerifier;
    private readonly TimeProvider _timeProvider;
    private Guid _pendingChallengeId;
    private string? _pendingEmail;

    public LicenseAccountService(
        ILicenseApiClient apiClient,
        ILicenseStore licenseStore,
        IDeviceFingerprintProvider fingerprintProvider,
        IFeatureEntitlementService entitlementService,
        ILicenseTokenVerifier? tokenVerifier = null,
        TimeProvider? timeProvider = null)
    {
        _apiClient = apiClient;
        _licenseStore = licenseStore;
        _fingerprintProvider = fingerprintProvider;
        _entitlementService = entitlementService;
        _tokenVerifier = tokenVerifier;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public bool IsBackendConfigured => _apiClient.IsConfigured;

    public bool HasPendingChallenge => _pendingChallengeId != Guid.Empty;

    public EntitlementSnapshot GetSnapshot() => _entitlementService.GetCurrentEntitlement();

    public StoredLicenseState? GetStoredState() => _licenseStore.Load();

    public string GetDeviceLabel() => Environment.MachineName;

    public async Task<LicenseApiOutcome> RequestOtpAsync(string email, CancellationToken ct = default)
    {
        var normalized = (email ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return new LicenseApiOutcome(false, "Masukkan alamat email yang valid.");
        }

        var result = await _apiClient.RequestOtpAsync(normalized, ct);
        if (!result.Succeeded || result.ChallengeId == Guid.Empty)
        {
            return new LicenseApiOutcome(false, result.Message ?? "Gagal mengirim kode OTP.");
        }

        _pendingChallengeId = result.ChallengeId;
        _pendingEmail = result.Email ?? normalized;
        return new LicenseApiOutcome(true, result.Message ?? $"Kode OTP 6 digit telah dikirim ke {_pendingEmail}.");
    }

    public async Task<RefreshApiResult> VerifyOtpAndActivateAsync(string email, string code, CancellationToken ct = default)
    {
        if (_pendingChallengeId == Guid.Empty)
        {
            return new RefreshApiResult(false, ErrorMessage: "Klik 'Kirim OTP' terlebih dahulu untuk mendapatkan kode baru.");
        }

        var verify = await _apiClient.VerifyOtpAsync(_pendingChallengeId, code.Trim(), ct);
        if (!verify.Succeeded || string.IsNullOrWhiteSpace(verify.SessionToken))
        {
            return new RefreshApiResult(false, ErrorMessage: verify.ErrorMessage ?? "Kode OTP salah atau sudah kedaluwarsa.");
        }

        var resolvedEmail = (verify.Email ?? _pendingEmail ?? email).Trim().ToLowerInvariant();
        _pendingChallengeId = Guid.Empty;
        _pendingEmail = null;

        // Save signed-in account state first so the user stays signed in even if they are on Free (no Creator subscription yet)
        // or have reached the 2-device limit; preserve an existing offline token for the same account until activation succeeds.
        var previous = _licenseStore.Load();
        var preservedToken = previous is not null
            && string.Equals(previous.AccountEmail?.Trim(), resolvedEmail, StringComparison.OrdinalIgnoreCase)
            ? previous.SignedToken
            : string.Empty;

        _licenseStore.Save(new StoredLicenseState(
            SignedToken: preservedToken,
            SessionToken: verify.SessionToken,
            AccountEmail: resolvedEmail,
            LastObservedUtc: _timeProvider.GetUtcNow()));

        return await ActivateOrRefreshInternalAsync(verify.SessionToken, resolvedEmail, isInitialSignIn: true, ct);
    }

    public async Task<RefreshApiResult> RefreshAsync(CancellationToken ct = default)
    {
        var stored = _licenseStore.Load();
        if (stored is null || string.IsNullOrWhiteSpace(stored.SessionToken))
        {
            return new RefreshApiResult(false, ErrorMessage: "Belum ada akun Switchly yang masuk.");
        }

        var email = stored.AccountEmail;
        if (string.IsNullOrWhiteSpace(email))
        {
            email = await _apiClient.GetCurrentAccountEmailAsync(stored.SessionToken, ct);
        }

        return await ActivateOrRefreshInternalAsync(stored.SessionToken, email, isInitialSignIn: false, ct);
    }

    public async Task RefreshInBackgroundAsync(CancellationToken ct = default)
    {
        if (!IsBackendConfigured)
        {
            return;
        }

        var stored = _licenseStore.Load();
        if (stored is null || string.IsNullOrWhiteSpace(stored.SessionToken))
        {
            return;
        }

        try
        {
            _ = await RefreshAsync(ct);
        }
        catch
        {
            // Keep offline token valid when network is unavailable.
        }
    }

    public async Task<bool> GetTrialEligibilityAsync(CancellationToken ct = default)
    {
        var stored = _licenseStore.Load();
        if (stored is null || string.IsNullOrWhiteSpace(stored.SessionToken) || !IsBackendConfigured)
        {
            return false;
        }

        if (_entitlementService.GetCurrentEntitlement().ActiveTier != SubscriptionTier.Free)
        {
            return false;
        }

        return await _apiClient.GetTrialEligibilityAsync(
            stored.SessionToken,
            _fingerprintProvider.GetInstallationId(),
            _fingerprintProvider.GetHardwareHash(),
            ct);
    }

    public async Task<RefreshApiResult> StartTrialAsync(CancellationToken ct = default)
    {
        var stored = _licenseStore.Load();
        if (stored is null || string.IsNullOrWhiteSpace(stored.SessionToken))
        {
            return new RefreshApiResult(false, ErrorMessage: "Masuk dengan email OTP terlebih dahulu sebelum mengaktifkan Trial 7 Hari.");
        }

        var installationId = _fingerprintProvider.GetInstallationId();
        var expectedHash = _fingerprintProvider.GetDeviceHash();
        var trial = await _apiClient.StartTrialAsync(
            stored.SessionToken,
            installationId,
            _fingerprintProvider.GetHardwareHash(),
            GetDeviceLabel(),
            ct);

        if (!trial.Succeeded || string.IsNullOrWhiteSpace(trial.EntitlementToken))
        {
            if (trial.IsUnauthorized)
            {
                _licenseStore.Clear();
            }

            return trial;
        }

        if (!IsTokenTrustedForDevice(trial.EntitlementToken, expectedHash))
        {
            return new RefreshApiResult(false, ErrorMessage: "Tanda tangan token trial dari server tidak valid.");
        }

        _licenseStore.Save(new StoredLicenseState(
            SignedToken: trial.EntitlementToken,
            SessionToken: stored.SessionToken,
            AccountEmail: stored.AccountEmail,
            LastObservedUtc: _timeProvider.GetUtcNow()));

        return new RefreshApiResult(
            true,
            EntitlementToken: trial.EntitlementToken,
            StatusMessage: "Trial Creator 7 Hari Gratis berhasil diaktifkan! Profil tanpa batas telah dibuka.");
    }

    public async Task<CheckoutApiResult> StartCheckoutAsync(string cadence, CancellationToken ct = default)
    {
        var stored = _licenseStore.Load();
        if (stored is null || string.IsNullOrWhiteSpace(stored.SessionToken))
        {
            return new CheckoutApiResult(false, ErrorMessage: "Masuk dengan email OTP terlebih dahulu sebelum memilih paket Creator.");
        }

        var result = await _apiClient.CreateCheckoutAsync(stored.SessionToken, cadence, ct);
        if (result.Succeeded)
        {
            if (!Uri.TryCreate(result.CheckoutUrl, UriKind.Absolute, out var uri)
                || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
                || !IsTrustedCheckoutHost(uri.Host))
            {
                return new CheckoutApiResult(false, ErrorMessage: "URL pembayaran tidak valid (wajib HTTPS resmi Midtrans).");
            }
        }

        return result;
    }

    private static bool IsTrustedCheckoutHost(string host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return false;
        }

        return string.Equals(host, "app.midtrans.com", StringComparison.OrdinalIgnoreCase)
            || string.Equals(host, "app.sandbox.midtrans.com", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".midtrans.com", StringComparison.OrdinalIgnoreCase);
    }

    public Task<IReadOnlyList<ActiveDeviceDto>> ListDevicesAsync(CancellationToken ct = default)
    {
        var stored = _licenseStore.Load();
        if (stored is null || string.IsNullOrWhiteSpace(stored.SessionToken))
        {
            return Task.FromResult<IReadOnlyList<ActiveDeviceDto>>(Array.Empty<ActiveDeviceDto>());
        }

        return _apiClient.ListDevicesAsync(stored.SessionToken, _fingerprintProvider.GetInstallationId(), ct);
    }

    public async Task<LicenseApiOutcome> RevokeDeviceAsync(Guid deviceId, bool isCurrentDevice, CancellationToken ct = default)
    {
        var stored = _licenseStore.Load();
        if (stored is null || string.IsNullOrWhiteSpace(stored.SessionToken))
        {
            return new LicenseApiOutcome(false, "Belum ada akun yang masuk.");
        }

        var outcome = await _apiClient.RevokeDeviceAsync(stored.SessionToken, deviceId, ct);
        if (outcome.Succeeded && isCurrentDevice)
        {
            _licenseStore.Save(stored with
            {
                SignedToken = string.Empty,
                LastObservedUtc = _timeProvider.GetUtcNow(),
            });
        }

        return outcome;
    }

    public async Task SignOutAsync(CancellationToken ct = default)
    {
        var stored = _licenseStore.Load();
        _pendingChallengeId = Guid.Empty;
        _pendingEmail = null;
        _licenseStore.Clear();

        if (stored is not null && !string.IsNullOrWhiteSpace(stored.SessionToken))
        {
            try
            {
                await _apiClient.LogoutAsync(stored.SessionToken, ct);
            }
            catch
            {
            }
        }
    }

    public void SignOut() => _ = SignOutAsync();

    private async Task<RefreshApiResult> ActivateOrRefreshInternalAsync(
        string sessionToken,
        string? accountEmail,
        bool isInitialSignIn,
        CancellationToken ct)
    {
        var installationId = _fingerprintProvider.GetInstallationId();
        var expectedHash = _fingerprintProvider.GetDeviceHash();

        if (!isInitialSignIn)
        {
            var refresh = await _apiClient.RefreshEntitlementAsync(sessionToken, installationId, ct);
            if (refresh.Succeeded && !string.IsNullOrWhiteSpace(refresh.EntitlementToken))
            {
                if (!IsTokenTrustedForDevice(refresh.EntitlementToken, expectedHash))
                {
                    return new RefreshApiResult(false, ErrorMessage: "Tanda tangan token lisensi tidak valid.");
                }

                _licenseStore.Save(new StoredLicenseState(
                    SignedToken: refresh.EntitlementToken,
                    SessionToken: sessionToken,
                    AccountEmail: accountEmail,
                    LastObservedUtc: _timeProvider.GetUtcNow()));

                return new RefreshApiResult(true, EntitlementToken: refresh.EntitlementToken, StatusMessage: "Lisensi Switchly Creator aktif dan diperbarui.");
            }

            if (refresh.IsUnauthorized)
            {
                _licenseStore.Clear();
                return new RefreshApiResult(false, ErrorMessage: "Sesi akun telah berakhir. Silakan masuk kembali dengan email OTP.", IsUnauthorized: true);
            }

            if (!refresh.IsSubscriptionInactive)
            {
                // Transient network error: preserve cached offline token.
                var existing = _licenseStore.Load();
                if (existing is not null && !string.IsNullOrEmpty(accountEmail) && string.IsNullOrEmpty(existing.AccountEmail))
                {
                    _licenseStore.Save(existing with { AccountEmail = accountEmail });
                }

                return refresh;
            }
        }

        // Either initial sign-in OR GET /entitlement returned 403 (device not activated yet after Midtrans checkout):
        // attempt POST /v1/licensing/devices/activate for this installationId.
        var activation = await _apiClient.ActivateDeviceAsync(sessionToken, installationId, GetDeviceLabel(), ct);
        switch (activation.Status)
        {
            case DeviceActivationStatus.Activated when !string.IsNullOrWhiteSpace(activation.EntitlementToken):
                if (!IsTokenTrustedForDevice(activation.EntitlementToken, expectedHash))
                {
                    return new RefreshApiResult(false, ErrorMessage: "Tanda tangan token lisensi dari server tidak valid.");
                }

                _licenseStore.Save(new StoredLicenseState(
                    SignedToken: activation.EntitlementToken,
                    SessionToken: sessionToken,
                    AccountEmail: accountEmail,
                    LastObservedUtc: _timeProvider.GetUtcNow()));

                return new RefreshApiResult(
                    true,
                    EntitlementToken: activation.EntitlementToken,
                    StatusMessage: "Switchly Creator aktif di perangkat ini! Profil tanpa batas telah dibuka.");

            case DeviceActivationStatus.SubscriptionRequired:
                _licenseStore.Save(new StoredLicenseState(
                    SignedToken: string.Empty,
                    SessionToken: sessionToken,
                    AccountEmail: accountEmail,
                    LastObservedUtc: _timeProvider.GetUtcNow()));

                return new RefreshApiResult(
                    true,
                    StatusMessage: isInitialSignIn
                        ? "Berhasil masuk! Klaim Trial Creator 7 Hari Gratis (jika belum pernah dipakai) atau pilih paket Bulanan/Tahunan/Permanen di bawah."
                        : "Belum ada pembayaran paket Creator yang tercatat aktif untuk akun ini.",
                    IsSubscriptionInactive: true);

            case DeviceActivationStatus.DeviceLimitReached:
                _licenseStore.Save(new StoredLicenseState(
                    SignedToken: string.Empty,
                    SessionToken: sessionToken,
                    AccountEmail: accountEmail,
                    LastObservedUtc: _timeProvider.GetUtcNow()));

                return new RefreshApiResult(
                    false,
                    ErrorMessage: "Batas maksimal 2 perangkat aktif tercapai pada langganan Creator Anda. Nonaktifkan salah satu perangkat lama pada daftar di bawah, lalu klik 'Aktifkan / Perbarui Status Lisensi'.");

            case DeviceActivationStatus.PermanentBoundToOtherWindows:
                _licenseStore.Save(new StoredLicenseState(
                    SignedToken: string.Empty,
                    SessionToken: sessionToken,
                    AccountEmail: accountEmail,
                    LastObservedUtc: _timeProvider.GetUtcNow()));

                return new RefreshApiResult(
                    false,
                    ErrorMessage: "Lisensi Creator Permanen pada akun ini terkunci pada instalasi Windows sebelumnya (hangus jika Windows rusak / di-install ulang). Silakan pilih paket baru di bawah untuk mengaktifkan perangkat ini.");

            case DeviceActivationStatus.Unauthorized:
                _licenseStore.Clear();
                return new RefreshApiResult(false, ErrorMessage: "Sesi login telah berakhir. Silakan minta kode OTP baru.", IsUnauthorized: true);

            default:
                return new RefreshApiResult(false, ErrorMessage: activation.ErrorMessage ?? "Tidak dapat menghubungi server lisensi saat ini.");
        }
    }

    private bool IsTokenTrustedForDevice(string signedToken, string expectedInstallationHash)
    {
        if (_tokenVerifier is null)
        {
            return true;
        }

        return _tokenVerifier.TryVerify(signedToken, out var payload)
            && payload is not null
            && string.Equals(payload.InstallationHash, expectedInstallationHash, StringComparison.OrdinalIgnoreCase);
    }
}
