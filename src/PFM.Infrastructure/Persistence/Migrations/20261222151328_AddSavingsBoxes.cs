using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PFM.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261222151328_AddSavingsBoxes : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "CK_Recurrences_Type",
            table: "Recurrences");

        migrationBuilder.AlterColumn<Guid>(
            name: "CategoryId",
            table: "Recurrences",
            type: "uniqueidentifier",
            nullable: true,
            oldClrType: typeof(Guid),
            oldType: "uniqueidentifier");

        migrationBuilder.AddColumn<Guid>(
            name: "SavingsBoxId",
            table: "Recurrences",
            type: "uniqueidentifier",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "SavingsBoxes",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Purpose = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                TargetAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                Deadline = table.Column<DateOnly>(type: "date", nullable: true),
                LinkedSourceId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                OpeningTransactionId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                OperationCount = table.Column<int>(type: "int", nullable: false),
                Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: true),
                CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_SavingsBoxes", x => x.Id);
                table.UniqueConstraint("AK_SavingsBoxes_UserId_Id", x => new { x.UserId, x.Id });
                table.CheckConstraint("CK_SavingsBoxes_LinkedSource", "[LinkedSourceId] IS NULL OR [LinkedSourceId] <> [Id]");
                table.CheckConstraint("CK_SavingsBoxes_TargetAmount", "[TargetAmount] IS NULL OR [TargetAmount] > 0");
                table.ForeignKey(
                    name: "FK_SavingsBoxes_AspNetUsers_UserId",
                    column: x => x.UserId,
                    principalTable: "AspNetUsers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_SavingsBoxes_FinancialSources_UserId_Id",
                    columns: x => new { x.UserId, x.Id },
                    principalTable: "FinancialSources",
                    principalColumns: new[] { "UserId", "Id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_SavingsBoxes_FinancialSources_UserId_LinkedSourceId",
                    columns: x => new { x.UserId, x.LinkedSourceId },
                    principalTable: "FinancialSources",
                    principalColumns: new[] { "UserId", "Id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_SavingsBoxes_Transactions_UserId_OpeningTransactionId",
                    columns: x => new { x.UserId, x.OpeningTransactionId },
                    principalTable: "Transactions",
                    principalColumns: new[] { "UserId", "Id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Recurrences_UserId_SavingsBoxId",
            table: "Recurrences",
            columns: new[] { "UserId", "SavingsBoxId" });

        migrationBuilder.AddCheckConstraint(
            name: "CK_Recurrences_Target",
            table: "Recurrences",
            sql: "([Type] IN ('Income', 'Expense') AND [CategoryId] IS NOT NULL AND [SavingsBoxId] IS NULL) OR ([Type] = 'Transfer' AND [CategoryId] IS NULL AND [SavingsBoxId] IS NOT NULL)");

        migrationBuilder.AddCheckConstraint(
            name: "CK_Recurrences_Type",
            table: "Recurrences",
            sql: "[Type] IN ('Income', 'Expense', 'Transfer')");

        migrationBuilder.CreateIndex(
            name: "IX_SavingsBoxes_UserId_LinkedSourceId",
            table: "SavingsBoxes",
            columns: new[] { "UserId", "LinkedSourceId" });

        migrationBuilder.CreateIndex(
            name: "IX_SavingsBoxes_UserId_OpeningTransactionId",
            table: "SavingsBoxes",
            columns: new[] { "UserId", "OpeningTransactionId" });

        migrationBuilder.AddForeignKey(
            name: "FK_Recurrences_SavingsBoxes_UserId_SavingsBoxId",
            table: "Recurrences",
            columns: new[] { "UserId", "SavingsBoxId" },
            principalTable: "SavingsBoxes",
            principalColumns: new[] { "UserId", "Id" },
            onDelete: ReferentialAction.Restrict);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_Recurrences_SavingsBoxes_UserId_SavingsBoxId",
            table: "Recurrences");

        migrationBuilder.DropTable(
            name: "SavingsBoxes");

        migrationBuilder.DropIndex(
            name: "IX_Recurrences_UserId_SavingsBoxId",
            table: "Recurrences");

        migrationBuilder.DropCheckConstraint(
            name: "CK_Recurrences_Target",
            table: "Recurrences");

        migrationBuilder.DropCheckConstraint(
            name: "CK_Recurrences_Type",
            table: "Recurrences");

        migrationBuilder.DropColumn(
            name: "SavingsBoxId",
            table: "Recurrences");

        migrationBuilder.AlterColumn<Guid>(
            name: "CategoryId",
            table: "Recurrences",
            type: "uniqueidentifier",
            nullable: false,
            defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
            oldClrType: typeof(Guid),
            oldType: "uniqueidentifier",
            oldNullable: true);

        migrationBuilder.AddCheckConstraint(
            name: "CK_Recurrences_Type",
            table: "Recurrences",
            sql: "[Type] IN ('Income', 'Expense')");
    }
}
