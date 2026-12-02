using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Switchly.Application.Entitlements;

namespace Switchly.Infrastructure.Entitlements;

/// <summary>
/// HTTPS client for the live production <c>Switchly.Licensing.Api</c> (<c>https://api.switchly.site</c>, D19).
/// Pins the production ECDSA P-256 public key (SHA-256 fingerprint <c>DC9E5634D92538F338D0058CDFBA39D8221CD073FCB910B1565BE9966FE1A782</c>).
/// </summary>
public sealed class HttpLicenseApiClient : ILicenseApiClient, IDisposable
{
    private readonly HttpClient _httpClient;
    private readonly string _baseUrl;

    public HttpLicenseApiClient(LicenseClientConfig config)
    {
        _baseUrl = (config.ApiBaseUrl ?? string.Empty).Trim().TrimEnd('/');
        IsConfigured = config.IsConfigured && Uri.TryCreate(_baseUrl, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttps || uri.IsLoopback);

        _httpClient = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromSeconds(15),
            MaxResponseContentBufferSize = 256 * 1024,
        };
    }

    public bool IsConfigured { get; }

    public void Dispose() => _httpClient.Dispose();

    public async Task<OtpRequestApiResult> RequestOtpAsync(string email, CancellationToken ct = default)
    {
        if (!IsConfigured)
        {
            return new OtpRequestApiResult(false, Message: "Server lisensi belum dikonfigurasi.");
        }

        try
        {
            using var resp = await SendJsonAsync(HttpMethod.Post, "/v1/auth/request-code", new { email }, null, ct);
            var body = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
            {
                return new OtpRequestApiResult(false, Message: MapApiError(resp.StatusCode, body, "Gagal mengirim kode OTP."));
            }

            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (!root.TryGetProperty("challenge_id", out var chProp) || !chProp.TryGetGuid(out var challengeId))
            {
                return new OtpRequestApiResult(false, Message: "Respons server lisensi tidak valid.");
            }

            var resolvedEmail = TryGetString(root, "email") ?? email;
            return new OtpRequestApiResult(
                Succeeded: true,
                ChallengeId: challengeId,
                Email: resolvedEmail,
                Message: $"Kode OTP 6 digit telah dikirim ke {resolvedEmail}.");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return new OtpRequestApiResult(false, Message: "Tidak dapat terhubung ke server lisensi. Periksa koneksi internet Anda.");
        }
    }

    public async Task<OtpVerifyApiResult> VerifyOtpAsync(Guid challengeId, string code, CancellationToken ct = default)
    {
        if (!IsConfigured)
        {
            return new OtpVerifyApiResult(false, ErrorMessage: "Server lisensi belum dikonfigurasi.");
        }

        try
        {
            using var resp = await SendJsonAsync(
                HttpMethod.Post,
                "/v1/auth/verify-code",
                new { challengeId, code },
                null,
                ct);
            var body = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
            {
                var err = resp.StatusCode == HttpStatusCode.Unauthorized
                    ? "Kode OTP salah atau sudah kedaluwarsa."
                    : MapApiError(resp.StatusCode, body, "Verifikasi kode OTP gagal.");
                return new OtpVerifyApiResult(false, ErrorMessage: err);
            }

            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            return new OtpVerifyApiResult(
                Succeeded: true,
                Email: TryGetString(root, "email"),
                SessionToken: TryGetString(root, "access_token"));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return new OtpVerifyApiResult(false, ErrorMessage: "Gagal menghubungi server lisensi.");
        }
    }

    public async Task<string?> GetCurrentAccountEmailAsync(string sessionToken, CancellationToken ct = default)
    {
        if (!IsConfigured || string.IsNullOrWhiteSpace(sessionToken))
        {
            return null;
        }

        try
        {
            using var resp = await SendJsonAsync(HttpMethod.Get, "/v1/auth/me", null, sessionToken, ct);
            if (!resp.IsSuccessStatusCode)
            {
                return null;
            }

            var body = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(body);
            return TryGetString(doc.RootElement, "email");
        }
        catch
        {
            return null;
        }
    }

    public async Task<bool> GetTrialEligibilityAsync(
        string sessionToken,
        Guid installationId,
        string hardwareHash,
        CancellationToken ct = default)
    {
        if (!IsConfigured || string.IsNullOrWhiteSpace(sessionToken))
        {
            return false;
        }

        try
        {
            var path = $"/v1/licensing/trial/eligibility?installationId={installationId:D}&hardwareHash={Uri.EscapeDataString(hardwareHash ?? string.Empty)}";
            using var resp = await SendJsonAsync(HttpMethod.Get, path, null, sessionToken, ct);
            if (!resp.IsSuccessStatusCode)
            {
                return false;
            }

            var body = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.TryGetProperty("eligible", out var prop) && prop.ValueKind == JsonValueKind.True;
        }
        catch
        {
            return false;
        }
    }

    public async Task<RefreshApiResult> StartTrialAsync(
        string sessionToken,
        Guid installationId,
        string hardwareHash,
        string deviceLabel,
        CancellationToken ct = default)
    {
        if (!IsConfigured)
        {
            return new RefreshApiResult(false, ErrorMessage: "Server lisensi belum dikonfigurasi.");
        }

        try
        {
            using var resp = await SendJsonAsync(
                HttpMethod.Post,
                "/v1/licensing/trial/start",
                new { installationId, hardwareHash, deviceName = deviceLabel },
                sessionToken,
                ct);
            var body = await resp.Content.ReadAsStringAsync(ct);

            if (resp.IsSuccessStatusCode)
            {
                using var doc = JsonDocument.Parse(body);
                return new RefreshApiResult(
                    Succeeded: true,
                    EntitlementToken: TryGetString(doc.RootElement, "entitlement_token"));
            }

            if (resp.StatusCode == HttpStatusCode.Unauthorized)
            {
                return new RefreshApiResult(false, ErrorMessage: "Sesi akun telah berakhir. Silakan minta kode OTP baru.", IsUnauthorized: true);
            }

            return new RefreshApiResult(
                false,
                ErrorMessage: MapApiError(resp.StatusCode, body, "Gagal mengaktifkan Trial Creator 7 Hari."));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return new RefreshApiResult(false, ErrorMessage: "Tidak dapat terhubung ke server lisensi.");
        }
    }

    public async Task<DeviceActivationApiResult> ActivateDeviceAsync(
        string sessionToken,
        Guid installationId,
        string deviceLabel,
        CancellationToken ct = default)
    {
        if (!IsConfigured)
        {
            return new DeviceActivationApiResult(DeviceActivationStatus.Unavailable, ErrorMessage: "Server lisensi belum dikonfigurasi.");
        }

        try
        {
            using var resp = await SendJsonAsync(
                HttpMethod.Post,
                "/v1/licensing/devices/activate",
                new { installationId, deviceName = deviceLabel },
                sessionToken,
                ct);
            var body = await resp.Content.ReadAsStringAsync(ct);

            if (resp.IsSuccessStatusCode)
            {
                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;
                DateTimeOffset? expires = root.TryGetProperty("expires_at", out var exp) && exp.TryGetInt64(out var unix)
                    ? DateTimeOffset.FromUnixTimeSeconds(unix)
                    : null;
                return new DeviceActivationApiResult(
                    DeviceActivationStatus.Activated,
                    EntitlementToken: TryGetString(root, "entitlement_token"),
                    ExpiresAtUtc: expires);
            }

            if (resp.StatusCode == HttpStatusCode.Conflict)
            {
                var errCode = ExtractString(body, "error");
                return string.Equals(errCode, "permanent_bound_to_other_windows", StringComparison.OrdinalIgnoreCase)
                    ? new DeviceActivationApiResult(DeviceActivationStatus.PermanentBoundToOtherWindows)
                    : new DeviceActivationApiResult(DeviceActivationStatus.DeviceLimitReached);
            }

            return resp.StatusCode switch
            {
                HttpStatusCode.Forbidden => new DeviceActivationApiResult(DeviceActivationStatus.SubscriptionRequired),
                HttpStatusCode.Unauthorized => new DeviceActivationApiResult(DeviceActivationStatus.Unauthorized),
                _ => new DeviceActivationApiResult(
                    DeviceActivationStatus.Unavailable,
                    ErrorMessage: MapApiError(resp.StatusCode, body, "Gagal mengaktifkan perangkat.")),
            };
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return new DeviceActivationApiResult(
                DeviceActivationStatus.Unavailable,
                ErrorMessage: "Tidak dapat terhubung ke server lisensi.");
        }
    }

    public async Task<RefreshApiResult> RefreshEntitlementAsync(
        string sessionToken,
        Guid installationId,
        CancellationToken ct = default)
    {
        if (!IsConfigured)
        {
            return new RefreshApiResult(false, ErrorMessage: "Server lisensi belum dikonfigurasi.");
        }

        try
        {
            using var resp = await SendJsonAsync(
                HttpMethod.Get,
                $"/v1/licensing/entitlement?installationId={installationId:D}",
                null,
                sessionToken,
                ct);
            var body = await resp.Content.ReadAsStringAsync(ct);

            if (resp.IsSuccessStatusCode)
            {
                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;
                return new RefreshApiResult(
                    Succeeded: true,
                    EntitlementToken: TryGetString(root, "entitlement_token"));
            }

            if (resp.StatusCode == HttpStatusCode.Unauthorized)
            {
                return new RefreshApiResult(false, ErrorMessage: "Sesi akun berakhir.", IsUnauthorized: true);
            }

            if (resp.StatusCode == HttpStatusCode.Forbidden)
            {
                return new RefreshApiResult(false, ErrorMessage: "Perangkat atau langganan belum aktif.", IsSubscriptionInactive: true);
            }

            return new RefreshApiResult(false, ErrorMessage: MapApiError(resp.StatusCode, body, "Gagal memperbarui status lisensi."));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return new RefreshApiResult(false, ErrorMessage: "Tidak dapat terhubung ke server lisensi.");
        }
    }

    public async Task<CheckoutApiResult> CreateCheckoutAsync(
        string sessionToken,
        string cadence,
        CancellationToken ct = default)
    {
        if (!IsConfigured)
        {
            return new CheckoutApiResult(false, ErrorMessage: "Server lisensi belum dikonfigurasi.");
        }

        try
        {
            using var resp = await SendJsonAsync(
                HttpMethod.Post,
                "/v1/billing/checkout",
                new { cadence },
                sessionToken,
                ct);
            var body = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
            {
                return new CheckoutApiResult(false, ErrorMessage: MapApiError(resp.StatusCode, body, "Gagal membuat link pembayaran Midtrans."));
            }

            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            return new CheckoutApiResult(
                Succeeded: true,
                OrderId: TryGetString(root, "order_id"),
                CheckoutUrl: TryGetString(root, "redirect_url"));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return new CheckoutApiResult(false, ErrorMessage: "Gagal membuat transaksi Midtrans. Periksa koneksi internet Anda.");
        }
    }

    public async Task<IReadOnlyList<ActiveDeviceDto>> ListDevicesAsync(
        string sessionToken,
        Guid installationId,
        CancellationToken ct = default)
    {
        if (!IsConfigured)
        {
            return Array.Empty<ActiveDeviceDto>();
        }

        try
        {
            using var resp = await SendJsonAsync(
                HttpMethod.Get,
                $"/v1/licensing/devices?installationId={installationId:D}",
                null,
                sessionToken,
                ct);
            if (!resp.IsSuccessStatusCode)
            {
                return Array.Empty<ActiveDeviceDto>();
            }

            var body = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(body);
            var list = new List<ActiveDeviceDto>();
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in doc.RootElement.EnumerateArray())
                {
                    if (item.TryGetProperty("device_id", out var idProp) && idProp.TryGetGuid(out var id))
                    {
                        var seen = item.TryGetProperty("last_seen_at", out var seenProp) && seenProp.TryGetInt64(out var unix) && unix > 0
                            ? DateTimeOffset.FromUnixTimeSeconds(unix)
                            : DateTimeOffset.UtcNow;

                        list.Add(new ActiveDeviceDto(
                            Id: id,
                            DeviceLabel: TryGetString(item, "device_name") ?? "Windows PC",
                            LastSeenUtc: seen,
                            IsCurrentSession: item.TryGetProperty("is_current", out var cur) && cur.ValueKind == JsonValueKind.True,
                            IsLockedPermanent: item.TryGetProperty("is_locked_permanent", out var perm) && perm.ValueKind == JsonValueKind.True));
                    }
                }
            }

            return list;
        }
        catch
        {
            return Array.Empty<ActiveDeviceDto>();
        }
    }

    public async Task<LicenseApiOutcome> RevokeDeviceAsync(string sessionToken, Guid deviceId, CancellationToken ct = default)
    {
        if (!IsConfigured)
        {
            return new LicenseApiOutcome(false, "Server lisensi belum dikonfigurasi.");
        }

        try
        {
            using var resp = await SendJsonAsync(
                HttpMethod.Post,
                $"/v1/licensing/devices/{deviceId:D}/deactivate",
                null,
                sessionToken,
                ct);
            var body = await resp.Content.ReadAsStringAsync(ct);
            return resp.IsSuccessStatusCode
                ? new LicenseApiOutcome(true, "Perangkat berhasil dinonaktifkan.")
                : new LicenseApiOutcome(false, MapApiError(resp.StatusCode, body, "Gagal menonaktifkan perangkat."));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return new LicenseApiOutcome(false, "Tidak dapat terhubung ke server lisensi.");
        }
    }

    public async Task LogoutAsync(string sessionToken, CancellationToken ct = default)
    {
        if (!IsConfigured || string.IsNullOrWhiteSpace(sessionToken))
        {
            return;
        }

        try
        {
            using var resp = await SendJsonAsync(HttpMethod.Post, "/v1/auth/logout", null, sessionToken, ct);
        }
        catch
        {
        }
    }

    // Compile-time pinned production trust anchor for https://api.switchly.site (ECDSA P-256 SHA-256,
    // SHA-256 PEM fingerprint DC9E5634D92538F338D0058CDFBA39D8221CD073FCB910B1565BE9966FE1A782).
    public const string EmbeddedApiBaseUrl = "https://api.switchly.site";
    public const string EmbeddedPublicKeyBase64 =
        "LS0tLS1CRUdJTiBQVUJMSUMgS0VZLS0tLS0KTUZrd0V3WUhLb1pJemowQ0FRWUlLb1pJemowREFRY0RRZ0FFOExGc214aGNqcHhCVjZQbUFQMkhvWGtWNGl5SQpTQ2FTU3kxbkRhbkZVaklDRFhBUmtXaTgydktVS1JpQ3dWLzNmR3BzUVpIaXkwbkZqdGdYQUNUZXdRPT0KLS0tLS1FTkQgUFVCTElDIEtFWS0tLS0t";
    public const bool EmbeddedEnforceCommercialLimits = true;

    public static LicenseClientConfig LoadConfigFromDiskOrEnvironment(string dataDirectory)
    {
#if DEBUG
        var envUrl = Environment.GetEnvironmentVariable("SWITCHLY_LICENSE_API_URL");
        var envPub = Environment.GetEnvironmentVariable("SWITCHLY_ENTITLEMENT_PUBLIC_KEY_B64");
        var envEnforceRaw = Environment.GetEnvironmentVariable("SWITCHLY_ENFORCE_LICENSING");
        var envEnforce = string.IsNullOrWhiteSpace(envEnforceRaw)
            ? EmbeddedEnforceCommercialLimits
            : string.Equals(envEnforceRaw, "true", StringComparison.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(envUrl) && !string.IsNullOrWhiteSpace(envPub))
        {
            return new LicenseClientConfig(envUrl.Trim(), envPub.Trim(), envEnforce);
        }

        var configPath = Path.Combine(dataDirectory, "license-config.json");
        if (File.Exists(configPath))
        {
            try
            {
                var json = File.ReadAllText(configPath);
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                var url = TryGetString(root, "api_base_url") ?? EmbeddedApiBaseUrl;
                var pub = TryGetString(root, "ecdsa_public_key_b64") ?? EmbeddedPublicKeyBase64;
                var enforce = root.TryGetProperty("enforce_commercial_limits", out var enf)
                    ? enf.ValueKind == JsonValueKind.True
                    : EmbeddedEnforceCommercialLimits;
                return new LicenseClientConfig(url, pub, enforce);
            }
            catch
            {
            }
        }
#endif

        return new LicenseClientConfig(EmbeddedApiBaseUrl, EmbeddedPublicKeyBase64, EmbeddedEnforceCommercialLimits);
    }

    private async Task<HttpResponseMessage> SendJsonAsync(
        HttpMethod method,
        string path,
        object? body,
        string? bearerToken,
        CancellationToken ct)
    {
        using var req = new HttpRequestMessage(method, $"{_baseUrl}{path}");
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        if (body is not null)
        {
            req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        }

        if (!string.IsNullOrWhiteSpace(bearerToken))
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
        }

        return await _httpClient.SendAsync(req, ct).ConfigureAwait(false);
    }

    private static string MapApiError(HttpStatusCode statusCode, string body, string fallback)
    {
        var code = ExtractString(body, "error");
        return code switch
        {
            "invalid_email" => "Format alamat email tidak valid.",
            "invalid_code" => "Kode OTP harus berupa 6 digit angka.",
            "too_many_requests" => "Terlalu banyak permintaan kode OTP. Silakan tunggu beberapa menit lalu coba lagi.",
            "device_limit_reached" => "Batas maksimal 2 perangkat aktif tercapai.",
            "creator_subscription_required" => "Akun ini belum memiliki langganan Switchly Creator yang aktif.",
            "trial_already_used" => "Trial Creator 7 Hari Gratis sudah pernah digunakan pada email atau perangkat Windows ini.",
            "permanent_bound_to_other_windows" => "Lisensi Creator Permanen terikat pada instalasi Windows sebelumnya (hangus jika Windows rusak / di-install ulang).",
            "permanent_device_locked" => "Perangkat pada paket Creator Permanen terkunci pada 1 instalasi Windows dan tidak dapat dinonaktifkan.",
            _ when statusCode == HttpStatusCode.TooManyRequests => "Terlalu banyak percobaan. Silakan tunggu beberapa menit.",
            _ when statusCode == HttpStatusCode.ServiceUnavailable => "Layanan pengiriman email OTP sedang sibuk. Coba sesaat lagi.",
            _ => ExtractString(body, "detail") ?? fallback,
        };
    }

    private static string? ExtractString(string json, string propertyName)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return TryGetString(doc.RootElement, propertyName);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? TryGetString(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;
}
