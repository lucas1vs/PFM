using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PFM.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261222205206_AddSavingsBoxes : Migration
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

        migrationBuilder.CreateTable(
            name: "SavingsBoxClosures",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                SavingsBoxId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ReopenedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_SavingsBoxClosures", x => x.Id);
                table.ForeignKey(
                    name: "FK_SavingsBoxClosures_AspNetUsers_UserId",
                    column: x => x.UserId,
                    principalTable: "AspNetUsers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_SavingsBoxClosures_SavingsBoxes_UserId_SavingsBoxId",
                    columns: x => new { x.UserId, x.SavingsBoxId },
                    principalTable: "SavingsBoxes",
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
            name: "IX_SavingsBoxClosures_SavingsBoxId",
            table: "SavingsBoxClosures",
            column: "SavingsBoxId",
            unique: true,
            filter: "[ReopenedAt] IS NULL");

        migrationBuilder.CreateIndex(
            name: "IX_SavingsBoxClosures_UserId_SavingsBoxId",
            table: "SavingsBoxClosures",
            columns: new[] { "UserId", "SavingsBoxId" });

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

    /// <summary>
    /// Só desfaz sem caixinhas. A versão anterior não conhece o tipo SavingsBox, e apagar as fontes levaria junto os
    /// lançamentos: com qualquer dado do módulo, para antes da primeira alteração. O tratamento explícito está em
    /// scripts/sql/release-savings-boxes.sql.
    /// </summary>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            IF EXISTS (SELECT 1 FROM SavingsBoxes)
                OR EXISTS (SELECT 1 FROM FinancialSources WHERE Type = N'SavingsBox')
                OR EXISTS (SELECT 1 FROM Recurrences WHERE SavingsBoxId IS NOT NULL)
                THROW 50000, N'AddSavingsBoxes não foi desfeita: há caixinhas cadastradas, e desfazer perderia dados financeiros. Nada foi alterado. Rode antes scripts/sql/release-savings-boxes.sql, que as transforma em fontes comuns e preserva os lançamentos.', 1;
            """);

        migrationBuilder.DropForeignKey(
            name: "FK_Recurrences_SavingsBoxes_UserId_SavingsBoxId",
            table: "Recurrences");

        migrationBuilder.DropTable(
            name: "SavingsBoxClosures");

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
