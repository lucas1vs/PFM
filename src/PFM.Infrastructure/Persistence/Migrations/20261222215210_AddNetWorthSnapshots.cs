using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PFM.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261222215210_AddNetWorthSnapshots : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "NetWorthSnapshots",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Month = table.Column<DateOnly>(type: "date", nullable: false),
                CorrectionCount = table.Column<int>(type: "int", nullable: false),
                Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: true),
                CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                GeneralMoney = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                Benefits = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                SavingsBoxes = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                CardCredits = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                TotalAssets = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                CreditCards = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                InstallmentPlans = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                OtherObligations = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                TotalLiabilities = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                NetWorth = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_NetWorthSnapshots", x => x.Id);
                table.UniqueConstraint("AK_NetWorthSnapshots_UserId_Id", x => new { x.UserId, x.Id });
                table.CheckConstraint("CK_NetWorthSnapshots_Month", "DAY([Month]) = 1");
                table.CheckConstraint("CK_NetWorthSnapshots_Totals", "[GeneralMoney] >= 0 AND [Benefits] >= 0 AND [SavingsBoxes] >= 0 AND [CardCredits] >= 0 AND [CreditCards] >= 0 AND [InstallmentPlans] >= 0 AND [OtherObligations] >= 0 AND [TotalAssets] = [GeneralMoney] + [Benefits] + [SavingsBoxes] + [CardCredits] AND [TotalLiabilities] = [CreditCards] + [InstallmentPlans] + [OtherObligations] AND [NetWorth] = [TotalAssets] - [TotalLiabilities]");
                table.ForeignKey(
                    name: "FK_NetWorthSnapshots_AspNetUsers_UserId",
                    column: x => x.UserId,
                    principalTable: "AspNetUsers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "NetWorthCorrections",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                SnapshotId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Number = table.Column<int>(type: "int", nullable: false),
                Reason = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                GeneralMoney = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                Benefits = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                SavingsBoxes = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                CardCredits = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                TotalAssets = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                CreditCards = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                InstallmentPlans = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                OtherObligations = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                TotalLiabilities = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                NetWorth = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_NetWorthCorrections", x => x.Id);
                table.CheckConstraint("CK_NetWorthCorrections_Number", "[Number] >= 1");
                table.CheckConstraint("CK_NetWorthCorrections_Totals", "[GeneralMoney] >= 0 AND [Benefits] >= 0 AND [SavingsBoxes] >= 0 AND [CardCredits] >= 0 AND [CreditCards] >= 0 AND [InstallmentPlans] >= 0 AND [OtherObligations] >= 0 AND [TotalAssets] = [GeneralMoney] + [Benefits] + [SavingsBoxes] + [CardCredits] AND [TotalLiabilities] = [CreditCards] + [InstallmentPlans] + [OtherObligations] AND [NetWorth] = [TotalAssets] - [TotalLiabilities]");
                table.ForeignKey(
                    name: "FK_NetWorthCorrections_AspNetUsers_UserId",
                    column: x => x.UserId,
                    principalTable: "AspNetUsers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_NetWorthCorrections_NetWorthSnapshots_UserId_SnapshotId",
                    columns: x => new { x.UserId, x.SnapshotId },
                    principalTable: "NetWorthSnapshots",
                    principalColumns: new[] { "UserId", "Id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_NetWorthCorrections_SnapshotId_Number",
            table: "NetWorthCorrections",
            columns: new[] { "SnapshotId", "Number" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_NetWorthCorrections_UserId_SnapshotId",
            table: "NetWorthCorrections",
            columns: new[] { "UserId", "SnapshotId" });

        migrationBuilder.CreateIndex(
            name: "IX_NetWorthSnapshots_UserId_Month",
            table: "NetWorthSnapshots",
            columns: new[] { "UserId", "Month" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Os registros não dá para refazer: guardam o que valia antes dos lançamentos retroativos.
        migrationBuilder.Sql("""
            IF EXISTS (SELECT 1 FROM NetWorthSnapshots)
                THROW 50000, N'AddNetWorthSnapshots não foi desfeita: há patrimônio registrado, e desfazer apagaria esse histórico. Nada foi alterado. Se for mesmo para perdê-lo, apague antes as linhas de NetWorthCorrections e NetWorthSnapshots.', 1;
            """);

        migrationBuilder.DropTable(
            name: "NetWorthCorrections");

        migrationBuilder.DropTable(
            name: "NetWorthSnapshots");
    }
}
