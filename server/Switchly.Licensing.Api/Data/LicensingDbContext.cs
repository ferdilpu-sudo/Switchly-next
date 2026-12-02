using Microsoft.EntityFrameworkCore;

namespace Switchly.Licensing.Api.Data;

public sealed class LicensingDbContext(DbContextOptions<LicensingDbContext> options)
    : DbContext(options)
{
    public DbSet<UserAccountEntity> Users => Set<UserAccountEntity>();
    public DbSet<AuthChallengeEntity> AuthChallenges => Set<AuthChallengeEntity>();
    public DbSet<AuthSessionEntity> AuthSessions => Set<AuthSessionEntity>();
    public DbSet<SubscriptionEntity> Subscriptions => Set<SubscriptionEntity>();
    public DbSet<TrialGrantEntity> TrialGrants => Set<TrialGrantEntity>();
    public DbSet<DeviceActivationEntity> DeviceActivations => Set<DeviceActivationEntity>();
    public DbSet<BillingOrderEntity> BillingOrders => Set<BillingOrderEntity>();
    public DbSet<PaymentEventEntity> PaymentEvents => Set<PaymentEventEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<UserAccountEntity>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Email).HasMaxLength(254);
            entity.Property(x => x.NormalizedEmail).HasMaxLength(254);
            entity.HasIndex(x => x.NormalizedEmail).IsUnique();
        });

        modelBuilder.Entity<AuthChallengeEntity>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.CodeHash).HasMaxLength(64);
            entity.HasIndex(x => new { x.UserId, x.ExpiresAt });
        });

        modelBuilder.Entity<AuthSessionEntity>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.TokenHash).HasMaxLength(64);
            entity.HasIndex(x => x.TokenHash).IsUnique();
            entity.HasIndex(x => new { x.UserId, x.ExpiresAt });
        });

        modelBuilder.Entity<SubscriptionEntity>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Plan).HasMaxLength(32);
            entity.Property(x => x.Status).HasMaxLength(32);
            entity.Property(x => x.Provider).HasMaxLength(32);
            entity.Property(x => x.BoundInstallationHash).HasMaxLength(64);
            entity.HasIndex(x => x.UserId).IsUnique();
        });

        modelBuilder.Entity<TrialGrantEntity>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.EmailHash).HasMaxLength(64);
            entity.Property(x => x.HardwareHash).HasMaxLength(64);
            entity.Property(x => x.InstallationHash).HasMaxLength(64);
            entity.HasIndex(x => x.EmailHash).IsUnique();
            entity.HasIndex(x => x.HardwareHash).IsUnique();
            entity.HasIndex(x => x.InstallationHash).IsUnique();
        });

        modelBuilder.Entity<DeviceActivationEntity>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.InstallationHash).HasMaxLength(64);
            entity.Property(x => x.DeviceName).HasMaxLength(120);
            entity.HasIndex(x => new { x.UserId, x.InstallationHash }).IsUnique();
        });

        modelBuilder.Entity<BillingOrderEntity>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.ProviderOrderId).HasMaxLength(50);
            entity.Property(x => x.Cadence).HasMaxLength(16);
            entity.Property(x => x.Status).HasMaxLength(32);
            entity.Property(x => x.ProviderTransactionId).HasMaxLength(80);
            entity.HasIndex(x => x.ProviderOrderId).IsUnique();
        });

        modelBuilder.Entity<PaymentEventEntity>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Provider).HasMaxLength(32);
            entity.Property(x => x.ProviderEventId).HasMaxLength(80);
            entity.Property(x => x.ProviderOrderId).HasMaxLength(50);
            entity.Property(x => x.TransactionStatus).HasMaxLength(40);
            entity.HasIndex(x => new
            {
                x.Provider,
                x.ProviderEventId,
                x.TransactionStatus
            }).IsUnique();
        });
    }
}
