namespace Switchly.Licensing.Api.Data;

public sealed class UserAccountEntity
{
    public Guid Id { get; set; }
    public required string Email { get; set; }
    public required string NormalizedEmail { get; set; }
    public long CreatedAt { get; set; }
    public long UpdatedAt { get; set; }
}

public sealed class AuthChallengeEntity
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public required string CodeHash { get; set; }
    public int Attempts { get; set; }
    public long ExpiresAt { get; set; }
    public long? UsedAt { get; set; }
    public long CreatedAt { get; set; }
}

public sealed class AuthSessionEntity
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public required string TokenHash { get; set; }
    public long ExpiresAt { get; set; }
    public long? RevokedAt { get; set; }
    public long CreatedAt { get; set; }
}

public sealed class SubscriptionEntity
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public required string Plan { get; set; }
    public required string Status { get; set; }
    public required string Provider { get; set; }
    public long CurrentPeriodEnd { get; set; }
    public bool IsPermanent { get; set; }
    public string? BoundInstallationHash { get; set; }
    public long CreatedAt { get; set; }
    public long UpdatedAt { get; set; }
}

public sealed class TrialGrantEntity
{
    public Guid Id { get; set; }
    public required string EmailHash { get; set; }
    public required string HardwareHash { get; set; }
    public required string InstallationHash { get; set; }
    public long CreatedAt { get; set; }
    public long ExpiresAt { get; set; }
}

public sealed class DeviceActivationEntity
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public required string InstallationHash { get; set; }
    public string? DeviceName { get; set; }
    public bool IsActive { get; set; }
    public long CreatedAt { get; set; }
    public long LastSeenAt { get; set; }
    public long? DeactivatedAt { get; set; }
}

public sealed class BillingOrderEntity
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public required string ProviderOrderId { get; set; }
    public required string Cadence { get; set; }
    public int AmountIdr { get; set; }
    public required string Status { get; set; }
    public string? ProviderTransactionId { get; set; }
    public long? EntitlementAppliedAt { get; set; }
    public long CreatedAt { get; set; }
    public long UpdatedAt { get; set; }
}

public sealed class PaymentEventEntity
{
    public Guid Id { get; set; }
    public required string Provider { get; set; }
    public required string ProviderEventId { get; set; }
    public required string ProviderOrderId { get; set; }
    public required string TransactionStatus { get; set; }
    public long CreatedAt { get; set; }
}
