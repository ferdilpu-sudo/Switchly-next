using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Switchly.Licensing.Api.Data.Migrations;

[DbContext(typeof(LicensingDbContext))]
[Migration("20261201140000_AddTrialAndPermanentPlan")]
public sealed class AddTrialAndPermanentPlan : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "IsPermanent",
            table: "Subscriptions",
            type: "INTEGER",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<string>(
            name: "BoundInstallationHash",
            table: "Subscriptions",
            type: "TEXT",
            maxLength: 64,
            nullable: true);

        migrationBuilder.CreateTable(
            name: "TrialGrants",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                EmailHash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                HardwareHash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                InstallationHash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                ExpiresAt = table.Column<long>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_TrialGrants", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_TrialGrants_EmailHash",
            table: "TrialGrants",
            column: "EmailHash",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_TrialGrants_HardwareHash",
            table: "TrialGrants",
            column: "HardwareHash",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_TrialGrants_InstallationHash",
            table: "TrialGrants",
            column: "InstallationHash",
            unique: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "TrialGrants");

        migrationBuilder.DropColumn(
            name: "BoundInstallationHash",
            table: "Subscriptions");

        migrationBuilder.DropColumn(
            name: "IsPermanent",
            table: "Subscriptions");
    }
}
