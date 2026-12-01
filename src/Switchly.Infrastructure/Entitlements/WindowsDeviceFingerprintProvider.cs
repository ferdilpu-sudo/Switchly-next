using System.Security.Cryptography;
using System.Text;
using Switchly.Application.Entitlements;
using Switchly.Application.Security;

namespace Switchly.Infrastructure.Entitlements;

/// <summary>
/// Manages the persistent per-installation <see cref="Guid"/> and its one-way SHA-256 hex digest
/// (<c>SHA256(installationId.ToString("D"))</c>) expected by the live <c>Switchly.Licensing.Api</c>.
/// Automatically migrates an existing v1 installation ID from <c>%LOCALAPPDATA%\Switchly\Licensing\installation.id</c>
/// on first run so returning Creator customers keep their activated device slot.
/// </summary>
public sealed class WindowsDeviceFingerprintProvider : IDeviceFingerprintProvider
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Switchly.InstallationId.v2");

    private readonly string _installationFilePath;
    private readonly ILocalDataProtector? _protector;
    private readonly string? _legacyV1LicensingDir;
    private readonly object _sync = new();
    private Guid _cachedInstallationId;
    private string? _cachedHash;

    public WindowsDeviceFingerprintProvider(
        string dataDirectory,
        ILocalDataProtector? protector = null,
        string? legacyV1LicensingDir = null)
    {
        _installationFilePath = Path.Combine(dataDirectory, "installation.dpapi");
        _protector = protector;
        _legacyV1LicensingDir = legacyV1LicensingDir;
    }

    public Guid GetInstallationId()
    {
        lock (_sync)
        {
            if (_cachedInstallationId != Guid.Empty)
            {
                return _cachedInstallationId;
            }

            if (TryReadPersistedId(out var existing))
            {
                _cachedInstallationId = existing;
                return existing;
            }

            if (TryMigrateLegacyV1Id(out var migrated))
            {
                PersistId(migrated);
                _cachedInstallationId = migrated;
                return migrated;
            }

            var created = Guid.NewGuid();
            PersistId(created);
            _cachedInstallationId = created;
            return created;
        }
    }

    public string GetDeviceHash()
    {
        lock (_sync)
        {
            if (_cachedHash is not null)
            {
                return _cachedHash;
            }

            var id = GetInstallationId();
            _cachedHash = ComputeInstallationHash(id);
            return _cachedHash;
        }
    }

    public static string ComputeInstallationHash(Guid installationId) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(installationId.ToString("D"))))
            .ToLowerInvariant();

    private bool TryReadPersistedId(out Guid id)
    {
        id = Guid.Empty;
        if (!File.Exists(_installationFilePath))
        {
            return false;
        }

        try
        {
            var raw = File.ReadAllBytes(_installationFilePath);
            var protector = _protector ?? (OperatingSystem.IsWindows() ? new Security.WindowsDpapiProtector() : null);
            var clear = protector is not null ? protector.Unprotect(raw, Entropy) : raw;

            var text = Encoding.UTF8.GetString(clear).Trim();
            return Guid.TryParse(text, out id) && id != Guid.Empty;
        }
        catch
        {
            return false;
        }
    }

    private bool TryMigrateLegacyV1Id(out Guid id)
    {
        id = Guid.Empty;
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        var v1Dir = _legacyV1LicensingDir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Switchly",
            "Licensing");
        var v1Path = Path.Combine(v1Dir, "installation.id");
        if (!File.Exists(v1Path))
        {
            return false;
        }

        try
        {
            var raw = File.ReadAllBytes(v1Path);
            if (raw.Length is >= 32 and <= 40)
            {
                var plainText = Encoding.UTF8.GetString(raw).Trim();
                if (Guid.TryParseExact(plainText, "D", out id) && id != Guid.Empty)
                {
                    return true;
                }
            }

            // v1 DpapiSecretStore uses CryptUnprotectData with null optionalEntropy (entropy = default).
            var protector = _protector ?? new Security.WindowsDpapiProtector();
            var clear = protector.Unprotect(raw);
            var text = Encoding.UTF8.GetString(clear).Trim();
            return Guid.TryParse(text, out id) && id != Guid.Empty;
        }
        catch
        {
            id = Guid.Empty;
            return false;
        }
    }

    private void PersistId(Guid id)
    {
        try
        {
            var dir = Path.GetDirectoryName(_installationFilePath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var clear = Encoding.UTF8.GetBytes(id.ToString("D"));
            var protector = _protector ?? (OperatingSystem.IsWindows() ? new Security.WindowsDpapiProtector() : null);
            var stored = protector is not null ? protector.Protect(clear, Entropy) : clear;

            var tmp = $"{_installationFilePath}.{Guid.NewGuid():N}.tmp";
            File.WriteAllBytes(tmp, stored);
            File.Move(tmp, _installationFilePath, overwrite: true);
        }
        catch
        {
            // Keep in-memory ID for current session if disk write fails.
        }
    }
}
