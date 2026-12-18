using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PFM.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261218171522_AddRecurrences : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddUniqueConstraint(
            name: "AK_Transactions_UserId_Id",
            table: "Transactions",
            columns: new[] { "UserId", "Id" });

        migrationBuilder.CreateTable(
            name: "Recurrences",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Type = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                Description = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                Amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                SourceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                CategoryId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Frequency = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                StartDate = table.Column<DateOnly>(type: "date", nullable: false),
                EndDate = table.Column<DateOnly>(type: "date", nullable: true),
                Status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                GeneratedThrough = table.Column<DateOnly>(type: "date", nullable: true),
                UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                PausedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                EndedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: true),
                CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Recurrences", x => x.Id);
                table.UniqueConstraint("AK_Recurrences_UserId_Id", x => new { x.UserId, x.Id });
                table.CheckConstraint("CK_Recurrences_Amount", "[Amount] > 0");
                table.CheckConstraint("CK_Recurrences_EndDate", "[EndDate] IS NULL OR [EndDate] >= [StartDate]");
                table.CheckConstraint("CK_Recurrences_Frequency", "[Frequency] IN ('Daily', 'Weekly', 'Monthly', 'Yearly')");
                table.CheckConstraint("CK_Recurrences_Status", "[Status] IN ('Active', 'Paused', 'Ended')");
                table.CheckConstraint("CK_Recurrences_Type", "[Type] IN ('Income', 'Expense')");
                table.ForeignKey(
                    name: "FK_Recurrences_AspNetUsers_UserId",
                    column: x => x.UserId,
                    principalTable: "AspNetUsers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_Recurrences_Categories_CategoryId",
                    column: x => x.CategoryId,
                    principalTable: "Categories",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_Recurrences_FinancialSources_UserId_SourceId",
                    columns: x => new { x.UserId, x.SourceId },
                    principalTable: "FinancialSources",
                    principalColumns: new[] { "UserId", "Id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "RecurrenceOccurrences",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                RecurrenceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ScheduledDate = table.Column<DateOnly>(type: "date", nullable: false),
                TransactionId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                SkippedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_RecurrenceOccurrences", x => x.Id);
                table.ForeignKey(
                    name: "FK_RecurrenceOccurrences_AspNetUsers_UserId",
                    column: x => x.UserId,
                    principalTable: "AspNetUsers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_RecurrenceOccurrences_Recurrences_UserId_RecurrenceId",
                    columns: x => new { x.UserId, x.RecurrenceId },
                    principalTable: "Recurrences",
                    principalColumns: new[] { "UserId", "Id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_RecurrenceOccurrences_Transactions_UserId_TransactionId",
                    columns: x => new { x.UserId, x.TransactionId },
                    principalTable: "Transactions",
                    principalColumns: new[] { "UserId", "Id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_RecurrenceOccurrences_RecurrenceId_ScheduledDate",
            table: "RecurrenceOccurrences",
            columns: new[] { "RecurrenceId", "ScheduledDate" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_RecurrenceOccurrences_TransactionId",
            table: "RecurrenceOccurrences",
            column: "TransactionId",
            unique: true,
            filter: "[TransactionId] IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_RecurrenceOccurrences_UserId_RecurrenceId",
            table: "RecurrenceOccurrences",
            columns: new[] { "UserId", "RecurrenceId" });

        migrationBuilder.CreateIndex(
            name: "IX_RecurrenceOccurrences_UserId_TransactionId",
            table: "RecurrenceOccurrences",
            columns: new[] { "UserId", "TransactionId" });

        migrationBuilder.CreateIndex(
            name: "IX_Recurrences_CategoryId",
            table: "Recurrences",
            column: "CategoryId");

        migrationBuilder.CreateIndex(
            name: "IX_Recurrences_UserId_SourceId",
            table: "Recurrences",
            columns: new[] { "UserId", "SourceId" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "RecurrenceOccurrences");

        migrationBuilder.DropTable(
            name: "Recurrences");

        migrationBuilder.DropUniqueConstraint(
            name: "AK_Transactions_UserId_Id",
            table: "Transactions");
    }
}
