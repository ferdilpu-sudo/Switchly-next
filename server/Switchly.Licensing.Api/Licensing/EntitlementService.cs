using Microsoft.EntityFrameworkCore;
using Switchly.Core.Licensing;
using Switchly.Licensing.Api.Data;
using Switchly.Licensing.Api.Security;

namespace Switchly.Licensing.Api.Licensing;

public sealed class EntitlementService(
    LicensingDbContext db,
    EntitlementSigner signer,
    KeyedOperationGate<Guid> operationGate)
{
    public const int MaxCreatorDevices = 2;
    private const long OfflineTokenLifetimeSeconds = 7L * 24 * 60 * 60;

    public async Task<bool> IsTrialEligibleAsync(
        Guid userId,
        string userNormalizedEmail,
        Guid installationId,
        string? hardwareHash,
        CancellationToken cancellationToken)
    {
        if (installationId == Guid.Empty)
            return false;

        var hasAnySubscription = await db.Subscriptions.AnyAsync(
            x => x.UserId == userId,
            cancellationToken);
        if (hasAnySubscription)
            return false;

        var emailHash = ComputeCanonicalTrialEmailHash(userNormalizedEmail);
        var instHash = InstallationHash(installationId);
        var hwHash = NormalizeHardwareHash(hardwareHash, instHash);

        var alreadyClaimed = await db.TrialGrants.AnyAsync(
            x => x.EmailHash == emailHash
                 || x.InstallationHash == instHash
                 || x.HardwareHash == hwHash,
            cancellationToken);

        return !alreadyClaimed;
    }

    public Task<SignedEntitlement> StartTrialAsync(
        Guid userId,
        string userNormalizedEmail,
        StartTrialRequest request,
        CancellationToken cancellationToken) =>
        operationGate.RunAsync(
            userId,
            () => StartTrialCoreAsync(userId, userNormalizedEmail, request, cancellationToken),
            cancellationToken);

    private async Task<SignedEntitlement> StartTrialCoreAsync(
        Guid userId,
        string userNormalizedEmail,
        StartTrialRequest request,
        CancellationToken cancellationToken)
    {
        if (request.InstallationId == Guid.Empty)
            throw new ArgumentException("InstallationId is required.");

        var eligible = await IsTrialEligibleAsync(
            userId,
            userNormalizedEmail,
            request.InstallationId,
            request.HardwareHash,
            cancellationToken);
        if (!eligible)
            throw new TrialAlreadyUsedException();

        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var periodEnd = now + (SwitchlyPlans.TrialDurationDays * 86400L);
        var emailHash = ComputeCanonicalTrialEmailHash(userNormalizedEmail);
        var instHash = InstallationHash(request.InstallationId);
        var hwHash = NormalizeHardwareHash(request.HardwareHash, instHash);

        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);

        db.TrialGrants.Add(new TrialGrantEntity
        {
            Id = Guid.NewGuid(),
            EmailHash = emailHash,
            HardwareHash = hwHash,
            InstallationHash = instHash,
            CreatedAt = now,
            ExpiresAt = periodEnd
        });

        var subscription = new SubscriptionEntity
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Plan = "CREATOR",
            Status = "ACTIVE",
            Provider = "TRIAL",
            IsPermanent = false,
            BoundInstallationHash = null,
            CurrentPeriodEnd = periodEnd,
            CreatedAt = now,
            UpdatedAt = now
        };
        db.Subscriptions.Add(subscription);

        var activation = await db.DeviceActivations.SingleOrDefaultAsync(
            x => x.UserId == userId && x.InstallationHash == instHash,
            cancellationToken);
        if (activation is null)
        {
            activation = new DeviceActivationEntity
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                InstallationHash = instHash,
                DeviceName = NormalizeDeviceName(request.DeviceName),
                CreatedAt = now,
                LastSeenAt = now,
                IsActive = true
            };
            db.DeviceActivations.Add(activation);
        }
        else
        {
            activation.IsActive = true;
            activation.DeactivatedAt = null;
            activation.LastSeenAt = now;
            activation.DeviceName = NormalizeDeviceName(request.DeviceName);
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            throw new TrialAlreadyUsedException();
        }

        return Issue(userId, instHash, subscription);
    }

    public Task<SignedEntitlement?> ActivateAsync(
        Guid userId,
        ActivateDeviceRequest request,
        CancellationToken cancellationToken) =>
        operationGate.RunAsync(
            userId,
            () => ActivateCoreAsync(
                userId,
                request,
                cancellationToken),
            cancellationToken);

    private async Task<SignedEntitlement?> ActivateCoreAsync(
        Guid userId,
        ActivateDeviceRequest request,
        CancellationToken cancellationToken)
    {
        if (request.InstallationId == Guid.Empty)
            throw new ArgumentException("InstallationId is required.");

        var subscription = await GetActiveSubscriptionAsync(
            userId,
            cancellationToken);
        if (subscription is null)
            return null;

        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var installationHash = InstallationHash(request.InstallationId);

        if (subscription.IsPermanent)
        {
            if (string.IsNullOrWhiteSpace(subscription.BoundInstallationHash))
            {
                // Permanently bind Rp 350k license to this single Windows installation on first activation.
                subscription.BoundInstallationHash = installationHash;
                subscription.UpdatedAt = now;

                var otherActivations = await db.DeviceActivations
                    .Where(x => x.UserId == userId && x.InstallationHash != installationHash && x.IsActive)
                    .ToListAsync(cancellationToken);
                foreach (var other in otherActivations)
                {
                    other.IsActive = false;
                    other.DeactivatedAt = now;
                }
            }
            else if (!string.Equals(subscription.BoundInstallationHash, installationHash, StringComparison.OrdinalIgnoreCase))
            {
                throw new PermanentLicenseBoundException();
            }
        }

        var activation = await db.DeviceActivations.SingleOrDefaultAsync(
            x => x.UserId == userId
                 && x.InstallationHash == installationHash,
            cancellationToken);

        if (!subscription.IsPermanent && (activation is null || !activation.IsActive))
        {
            var activeCount = await db.DeviceActivations.CountAsync(
                x => x.UserId == userId && x.IsActive,
                cancellationToken);
            if (activeCount >= MaxCreatorDevices)
                throw new DeviceLimitReachedException(MaxCreatorDevices);
        }

        if (activation is null)
        {
            activation = new DeviceActivationEntity
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                InstallationHash = installationHash,
                CreatedAt = now,
                LastSeenAt = now,
                IsActive = true
            };
            db.DeviceActivations.Add(activation);
        }
        else
        {
            activation.IsActive = true;
            activation.DeactivatedAt = null;
            activation.LastSeenAt = now;
        }

        activation.DeviceName = NormalizeDeviceName(request.DeviceName);
        await db.SaveChangesAsync(cancellationToken);
        return Issue(userId, installationHash, subscription);
    }

    public Task<SignedEntitlement?> RefreshAsync(
        Guid userId,
        Guid installationId,
        CancellationToken cancellationToken) =>
        operationGate.RunAsync(
            userId,
            () => RefreshCoreAsync(
                userId,
                installationId,
                cancellationToken),
            cancellationToken);

    private async Task<SignedEntitlement?> RefreshCoreAsync(
        Guid userId,
        Guid installationId,
        CancellationToken cancellationToken)
    {
        if (installationId == Guid.Empty)
            throw new ArgumentException("InstallationId is required.");

        var subscription = await GetActiveSubscriptionAsync(
            userId,
            cancellationToken);
        if (subscription is null)
            return null;

        var installationHash = InstallationHash(installationId);
        if (subscription.IsPermanent
            && !string.IsNullOrWhiteSpace(subscription.BoundInstallationHash)
            && !string.Equals(subscription.BoundInstallationHash, installationHash, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var activation = await db.DeviceActivations.SingleOrDefaultAsync(
            x => x.UserId == userId
                 && x.InstallationHash == installationHash
                 && x.IsActive,
            cancellationToken);
        if (activation is null)
            return null;

        activation.LastSeenAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        await db.SaveChangesAsync(cancellationToken);
        return Issue(userId, installationHash, subscription);
    }

    public Task<bool> DeactivateAsync(
        Guid userId,
        Guid installationId,
        CancellationToken cancellationToken) =>
        operationGate.RunAsync(
            userId,
            async () =>
            {
                var installationHash = InstallationHash(installationId);
                var subscription = await GetActiveSubscriptionAsync(userId, cancellationToken);
                if (subscription is { IsPermanent: true }
                    && string.Equals(subscription.BoundInstallationHash, installationHash, StringComparison.OrdinalIgnoreCase))
                {
                    throw new PermanentLicenseBoundException();
                }

                var activation = await db.DeviceActivations.SingleOrDefaultAsync(
                    x => x.UserId == userId
                         && x.InstallationHash == installationHash
                         && x.IsActive,
                    cancellationToken);
                if (activation is null)
                    return false;

                activation.IsActive = false;
                activation.DeactivatedAt =
                    DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                await db.SaveChangesAsync(cancellationToken);
                return true;
            },
            cancellationToken);

    private async Task<SubscriptionEntity?> GetActiveSubscriptionAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        return await db.Subscriptions.SingleOrDefaultAsync(
            x => x.UserId == userId
                 && x.Plan == "CREATOR"
                 && x.Status == "ACTIVE"
                 && x.CurrentPeriodEnd > now,
            cancellationToken);
    }

    private SignedEntitlement Issue(
        Guid userId,
        string installationHash,
        SubscriptionEntity subscription)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        // Permanent licenses bound to a single Windows installation receive a long-lived offline token
        // so the buyer never loses access even if completely offline for years on that Windows OS.
        var expiresAt = subscription.IsPermanent
            ? subscription.CurrentPeriodEnd
            : Math.Min(subscription.CurrentPeriodEnd, now + OfflineTokenLifetimeSeconds);

        var isTrial = string.Equals(subscription.Provider, "TRIAL", StringComparison.OrdinalIgnoreCase);
        var rights = SwitchlyPlans.Creator;
        return signer.Sign(new EntitlementPayload(
            1,
            userId,
            "Creator",
            installationHash,
            now,
            expiresAt,
            rights.MaxAccountProfiles,
            rights.MaxServicesWithAccounts,
            rights.MaxWorkspaceTabs,
            rights.AllowSecondaryWindows,
            rights.AllowCustomServices,
            IsPermanent: subscription.IsPermanent,
            IsTrial: isTrial,
            SubscriptionPeriodEnd: subscription.CurrentPeriodEnd));
    }

    public static string InstallationHash(Guid installationId) =>
        Hashing.Sha256Hex(installationId.ToString("D"));

    public static string ComputeCanonicalTrialEmailHash(string normalizedEmail)
    {
        var trimmed = normalizedEmail.Trim().ToUpperInvariant();
        var atIdx = trimmed.IndexOf('@');
        if (atIdx <= 0 || atIdx == trimmed.Length - 1)
        {
            return Hashing.Sha256Hex(trimmed);
        }

        var local = trimmed[..atIdx];
        var domain = trimmed[(atIdx + 1)..];

        var plusIdx = local.IndexOf('+');
        if (plusIdx > 0)
        {
            local = local[..plusIdx];
        }

        if (domain is "GMAIL.COM" or "GOOGLEMAIL.COM")
        {
            local = local.Replace(".", string.Empty, StringComparison.Ordinal);
            domain = "GMAIL.COM";
        }

        return Hashing.Sha256Hex($"{local}@{domain}");
    }

    private static string NormalizeHardwareHash(string? hardwareHash, string fallbackInstallationHash)
    {
        if (string.IsNullOrWhiteSpace(hardwareHash))
            return fallbackInstallationHash;

        var trimmed = hardwareHash.Trim().ToLowerInvariant();
        return trimmed.Length == 64 && trimmed.All(Uri.IsHexDigit)
            ? trimmed
            : Hashing.Sha256Hex(trimmed);
    }

    private static string? NormalizeDeviceName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var trimmed = value.Trim();
        return trimmed.Length <= 120 ? trimmed : trimmed[..120];
    }
}

public sealed class DeviceLimitReachedException(int limit) : Exception
{
    public int Limit { get; } = limit;
}

public sealed class TrialAlreadyUsedException() : Exception("Free 7-day trial has already been used.");

public sealed class PermanentLicenseBoundException() : Exception("Permanent license is permanently bound to its original Windows installation.");
