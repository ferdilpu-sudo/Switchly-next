using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Switchly.Application.Entitlements;
using Switchly.Application.Security;
using Switchly.Domain.Entitlements;

namespace Switchly.Infrastructure.Entitlements;

/// <summary>
/// Persists the local signed license state wrapped in Windows DPAPI (CurrentUser) with domain entropy.
/// Optionally migrates legacy Switchly v1 tokens (<c>%LOCALAPPDATA%\Switchly\Licensing\account.token</c> &amp;
/// <c>entitlement.token</c>) on first run so upgrading v1 Creator customers stay signed in seamlessly.
/// </summary>
public sealed class DpapiLicenseStore : ILicenseStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Switchly.LicenseState.v1");

    private readonly string _filePath;
    private readonly ILocalDataProtector _protector;
    private readonly string? _legacyV1LicensingDir;
    private readonly object _sync = new();
    private bool _legacyImportChecked;

    public DpapiLicenseStore(
        string filePath,
        ILocalDataProtector protector,
        string? legacyV1LicensingDir = null,
        bool importLegacyV1IfMissing = false)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException("License file path must not be empty.", nameof(filePath));
        }

        _filePath = filePath;
        _protector = protector;
        _legacyV1LicensingDir = importLegacyV1IfMissing
            ? (legacyV1LicensingDir ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Switchly",
                "Licensing"))
            : legacyV1LicensingDir;
        _legacyImportChecked = !importLegacyV1IfMissing && legacyV1LicensingDir is null;
    }

    public StoredLicenseState? Load()
    {
        lock (_sync)
        {
            if (!File.Exists(_filePath))
            {
                if (!_legacyImportChecked)
                {
                    _legacyImportChecked = true;
                    if (TryImportLegacyV1State() is { } imported)
                    {
                        SaveCore(imported);
                        return imported;
                    }
                }

                return null;
            }

            try
            {
                var encrypted = File.ReadAllBytes(_filePath);
                var plaintext = _protector.Unprotect(encrypted, Entropy);
                try
                {
                    return JsonSerializer.Deserialize<StoredLicenseState>(plaintext);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(plaintext);
                }
            }
            catch (Exception ex) when (ex is CryptographicException or JsonException or IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }

    public void Save(StoredLicenseState state)
    {
        ArgumentNullException.ThrowIfNull(state);

        lock (_sync)
        {
            _legacyImportChecked = true;
            SaveCore(state);
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            _legacyImportChecked = true;
            if (File.Exists(_filePath))
            {
                File.Delete(_filePath);
            }
        }
    }

    private void SaveCore(StoredLicenseState state)
    {
        var dir = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var plaintext = JsonSerializer.SerializeToUtf8Bytes(state);
        try
        {
            var encrypted = _protector.Protect(plaintext, Entropy);
            var tempPath = $"{_filePath}.{Guid.NewGuid():N}.tmp";
            File.WriteAllBytes(tempPath, encrypted);
            File.Move(tempPath, _filePath, overwrite: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    private StoredLicenseState? TryImportLegacyV1State()
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(_legacyV1LicensingDir) || !Directory.Exists(_legacyV1LicensingDir))
        {
            return null;
        }

        var sessionToken = TryUnprotectLegacyV1File(Path.Combine(_legacyV1LicensingDir, "account.token"));
        var entitlementToken = TryUnprotectLegacyV1File(Path.Combine(_legacyV1LicensingDir, "entitlement.token"));

        if (string.IsNullOrWhiteSpace(sessionToken) && string.IsNullOrWhiteSpace(entitlementToken))
        {
            return null;
        }

        return new StoredLicenseState(
            SignedToken: entitlementToken ?? string.Empty,
            SessionToken: sessionToken,
            AccountEmail: null,
            LastObservedUtc: DateTimeOffset.UtcNow);
    }

    private string? TryUnprotectLegacyV1File(string path)
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(path))
        {
            return null;
        }

        try
        {
            var raw = File.ReadAllBytes(path);
            // v1 DpapiSecretStore uses CryptUnprotectData with null optionalEntropy (entropy = default).
            var clear = _protector.Unprotect(raw);
            try
            {
                var value = Encoding.UTF8.GetString(clear).Trim();
                return string.IsNullOrWhiteSpace(value) ? null : value;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(clear);
            }
        }
        catch
        {
            return null;
        }
    }
}
