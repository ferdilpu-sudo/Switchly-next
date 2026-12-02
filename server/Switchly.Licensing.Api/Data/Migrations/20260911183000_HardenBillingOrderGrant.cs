using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Switchly.Licensing.Api.Data.Migrations;

[DbContext(typeof(LicensingDbContext))]
[Migration("20260911183000_HardenBillingOrderGrant")]
public sealed class HardenBillingOrderGrant : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<long>(
            name: "EntitlementAppliedAt",
            table: "BillingOrders",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.Sql(
            """
            UPDATE BillingOrders
            SET EntitlementAppliedAt = UpdatedAt
            WHERE Status = 'PAID'
              AND EntitlementAppliedAt IS NULL;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "EntitlementAppliedAt",
            table: "BillingOrders");
    }
}
