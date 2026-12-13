using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PFM.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261212192632_FinancialSourceNameUniqueAmongActive : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_FinancialSources_UserId_Name",
            table: "FinancialSources");

        migrationBuilder.CreateIndex(
            name: "IX_FinancialSources_UserId_Name",
            table: "FinancialSources",
            columns: new[] { "UserId", "Name" },
            unique: true,
            filter: "[ArchivedAt] IS NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_FinancialSources_UserId_Name",
            table: "FinancialSources");

        migrationBuilder.CreateIndex(
            name: "IX_FinancialSources_UserId_Name",
            table: "FinancialSources",
            columns: new[] { "UserId", "Name" },
            unique: true);
    }
}
