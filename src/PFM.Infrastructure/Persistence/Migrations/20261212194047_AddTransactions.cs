using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PFM.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261212194047_AddTransactions : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddUniqueConstraint(
            name: "AK_FinancialSources_UserId_Id",
            table: "FinancialSources",
            columns: new[] { "UserId", "Id" });

        migrationBuilder.CreateTable(
            name: "Transactions",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Type = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                Status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                Amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                Date = table.Column<DateOnly>(type: "date", nullable: false),
                Description = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                SourceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                DestinationSourceId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                CategoryId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                ConfirmedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                CanceledAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                ReversalOfId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                ReversedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: true),
                CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Transactions", x => x.Id);
                table.CheckConstraint("CK_Transactions_Amount", "([Type] = 'Adjustment' AND [Amount] <> 0) OR ([Type] <> 'Adjustment' AND [Amount] > 0)");
                table.CheckConstraint("CK_Transactions_Category", "([Type] IN ('Income', 'Expense') AND [CategoryId] IS NOT NULL) OR ([Type] IN ('Transfer', 'Adjustment') AND [CategoryId] IS NULL)");
                table.CheckConstraint("CK_Transactions_Destination", "([Type] = 'Transfer' AND [DestinationSourceId] IS NOT NULL AND [DestinationSourceId] <> [SourceId]) OR ([Type] <> 'Transfer' AND [DestinationSourceId] IS NULL)");
                table.CheckConstraint("CK_Transactions_Reversal", "([ReversalOfId] IS NULL OR ([Status] = 'Confirmed' AND [ReversedAt] IS NULL)) AND ([ReversedAt] IS NULL OR [Status] = 'Confirmed')");
                table.CheckConstraint("CK_Transactions_Status", "[Status] IN ('Pending', 'Confirmed', 'Canceled')");
                table.CheckConstraint("CK_Transactions_StatusDates", "([Status] = 'Pending' AND [ConfirmedAt] IS NULL AND [CanceledAt] IS NULL) OR ([Status] = 'Confirmed' AND [ConfirmedAt] IS NOT NULL AND [CanceledAt] IS NULL) OR ([Status] = 'Canceled' AND [ConfirmedAt] IS NULL AND [CanceledAt] IS NOT NULL)");
                table.CheckConstraint("CK_Transactions_Type", "[Type] IN ('Income', 'Expense', 'Transfer', 'Adjustment')");
                table.ForeignKey(
                    name: "FK_Transactions_AspNetUsers_UserId",
                    column: x => x.UserId,
                    principalTable: "AspNetUsers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_Transactions_Categories_CategoryId",
                    column: x => x.CategoryId,
                    principalTable: "Categories",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_Transactions_FinancialSources_UserId_DestinationSourceId",
                    columns: x => new { x.UserId, x.DestinationSourceId },
                    principalTable: "FinancialSources",
                    principalColumns: new[] { "UserId", "Id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_Transactions_FinancialSources_UserId_SourceId",
                    columns: x => new { x.UserId, x.SourceId },
                    principalTable: "FinancialSources",
                    principalColumns: new[] { "UserId", "Id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_Transactions_Transactions_ReversalOfId",
                    column: x => x.ReversalOfId,
                    principalTable: "Transactions",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Transactions_CategoryId",
            table: "Transactions",
            column: "CategoryId");

        migrationBuilder.CreateIndex(
            name: "IX_Transactions_ReversalOfId",
            table: "Transactions",
            column: "ReversalOfId",
            unique: true,
            filter: "[ReversalOfId] IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_Transactions_UserId_Date",
            table: "Transactions",
            columns: new[] { "UserId", "Date" });

        migrationBuilder.CreateIndex(
            name: "IX_Transactions_UserId_DestinationSourceId_Status",
            table: "Transactions",
            columns: new[] { "UserId", "DestinationSourceId", "Status" },
            filter: "[DestinationSourceId] IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_Transactions_UserId_SourceId_Status",
            table: "Transactions",
            columns: new[] { "UserId", "SourceId", "Status" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "Transactions");

        migrationBuilder.DropUniqueConstraint(
            name: "AK_FinancialSources_UserId_Id",
            table: "FinancialSources");
    }
}
