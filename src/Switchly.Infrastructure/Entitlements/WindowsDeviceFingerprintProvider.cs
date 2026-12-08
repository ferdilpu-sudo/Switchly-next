using System.Runtime.InteropServices;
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
    private string? _cachedHardwareHash;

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

            if (File.Exists(_installationFilePath))
            {
                if (TryReadPersistedIdWithRetry(out var existing))
                {
                    _cachedInstallationId = existing;
                    return existing;
                }

                // Never overwrite an existing installation.dpapi on transient IO/DPAPI failure,
                // because overwriting it permanently breaks Creator Permanent single-Windows binding (BUG-25).
                return Guid.NewGuid();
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

    public string GetHardwareHash()
    {
        lock (_sync)
        {
            if (_cachedHardwareHash is not null)
            {
                return _cachedHardwareHash;
            }

            var machineGuid = TryReadWindowsMachineGuid();
            _cachedHardwareHash = !string.IsNullOrWhiteSpace(machineGuid)
                ? Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"switchly-hw-v1:{machineGuid.Trim().ToLowerInvariant()}")))
                    .ToLowerInvariant()
                : GetDeviceHash();
            return _cachedHardwareHash;
        }
    }

    public static string ComputeInstallationHash(Guid installationId) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(installationId.ToString("D"))))
            .ToLowerInvariant();

    private static string? TryReadWindowsMachineGuid()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            const uint rrfRtRegSz = 0x00000002;
            const uint rrfSubkeyWow6464Key = 0x00010000;
            uint size = 256;
            var buffer = new char[128];
            var rc = RegGetValueW(
                new IntPtr(unchecked((int)0x80000002)), // HKEY_LOCAL_MACHINE
                @"SOFTWARE\Microsoft\Cryptography",
                "MachineGuid",
                rrfRtRegSz | rrfSubkeyWow6464Key,
                out _,
                buffer,
                ref size);

            if (rc != 0 || size < 2)
            {
                return null;
            }

            var charCount = Math.Max(0, (int)(size / 2) - 1);
            var value = new string(buffer, 0, Math.Min(charCount, buffer.Length)).Trim('\0', ' ', '\t', '\r', '\n');
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }
        catch
        {
            return null;
        }
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegGetValueW(
        IntPtr hkey,
        string lpSubKey,
        string lpValue,
        uint dwFlags,
        out uint pdwType,
        [Out] char[] pvData,
        ref uint pcbData);

    private bool TryReadPersistedIdWithRetry(out Guid id)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (TryReadPersistedId(out id, out var isTransientIo))
            {
                return true;
            }

            if (!isTransientIo || attempt == 2)
            {
                break;
            }

            Thread.Sleep(50);
        }

        id = Guid.Empty;
        return false;
    }

    private bool TryReadPersistedId(out Guid id, out bool isTransientIo)
    {
        id = Guid.Empty;
        isTransientIo = false;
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
        catch (IOException)
        {
            isTransientIo = true;
            return false;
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
