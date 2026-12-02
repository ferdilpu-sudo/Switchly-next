using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Switchly.Licensing.Api.Data;

namespace Switchly.Licensing.Api.Tests;

public sealed class BillingMigrationTests
{
    [Fact]
    public async Task GrantMarkerMigration_BackfillsExistingPaidOrders()
    {
        await using var connection =
            new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();

        var options = new DbContextOptionsBuilder<LicensingDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var db = new LicensingDbContext(options);
        var migrator = db.Database.GetService<IMigrator>();

        await migrator.MigrateAsync(
            "20260911063711_InitialLicensing");

        var id = Guid.NewGuid();
        var userId = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO BillingOrders
                (Id, UserId, ProviderOrderId, Cadence, AmountIdr,
                 Status, ProviderTransactionId, CreatedAt, UpdatedAt)
            VALUES
                ({id}, {userId}, {"sw-existing-paid"}, {"monthly"},
                 {35000}, {"PAID"}, {"trx-existing"}, {100L}, {200L});
            """);

        await migrator.MigrateAsync();

        var order = await db.BillingOrders.SingleAsync(
            x => x.Id == id);
        Assert.Equal(200L, order.EntitlementAppliedAt);
    }
}
