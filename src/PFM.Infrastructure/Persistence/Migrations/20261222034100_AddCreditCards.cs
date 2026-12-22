using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PFM.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261222034100_AddCreditCards : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "CK_Transactions_Category",
            table: "Transactions");

        migrationBuilder.DropCheckConstraint(
            name: "CK_Transactions_Type",
            table: "Transactions");

        migrationBuilder.AddColumn<Guid>(
            name: "CardInvoiceId",
            table: "Transactions",
            type: "uniqueidentifier",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "CreditCards",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false, collation: "Latin1_General_100_CI_AS"),
                Limit = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                ClosingDay = table.Column<int>(type: "int", nullable: false),
                DueDay = table.Column<int>(type: "int", nullable: false),
                OperationCount = table.Column<int>(type: "int", nullable: false),
                ArchivedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: true),
                CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CreditCards", x => x.Id);
                table.UniqueConstraint("AK_CreditCards_UserId_Id", x => new { x.UserId, x.Id });
                table.CheckConstraint("CK_CreditCards_Days", "[ClosingDay] BETWEEN 1 AND 31 AND [DueDay] BETWEEN 1 AND 31");
                table.CheckConstraint("CK_CreditCards_Limit", "[Limit] > 0");
                table.ForeignKey(
                    name: "FK_CreditCards_AspNetUsers_UserId",
                    column: x => x.UserId,
                    principalTable: "AspNetUsers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "CardInvoices",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                CardId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                CycleMonth = table.Column<DateOnly>(type: "date", nullable: false),
                StartDate = table.Column<DateOnly>(type: "date", nullable: false),
                ClosingDate = table.Column<DateOnly>(type: "date", nullable: false),
                DueDate = table.Column<DateOnly>(type: "date", nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CardInvoices", x => x.Id);
                table.UniqueConstraint("AK_CardInvoices_UserId_CardId_Id", x => new { x.UserId, x.CardId, x.Id });
                table.UniqueConstraint("AK_CardInvoices_UserId_Id", x => new { x.UserId, x.Id });
                table.CheckConstraint("CK_CardInvoices_CycleMonth", "DAY([CycleMonth]) = 1");
                table.CheckConstraint("CK_CardInvoices_Dates", "[StartDate] < [ClosingDate] AND [ClosingDate] <= [DueDate]");
                table.ForeignKey(
                    name: "FK_CardInvoices_AspNetUsers_UserId",
                    column: x => x.UserId,
                    principalTable: "AspNetUsers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_CardInvoices_CreditCards_UserId_CardId",
                    columns: x => new { x.UserId, x.CardId },
                    principalTable: "CreditCards",
                    principalColumns: new[] { "UserId", "Id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "CardPurchases",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                CardId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                CategoryId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Description = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                TotalAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                Date = table.Column<DateOnly>(type: "date", nullable: false),
                InstallmentCount = table.Column<int>(type: "int", nullable: false),
                Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: true),
                CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CardPurchases", x => x.Id);
                table.UniqueConstraint("AK_CardPurchases_UserId_CardId_Id", x => new { x.UserId, x.CardId, x.Id });
                table.CheckConstraint("CK_CardPurchases_InstallmentCount", "[InstallmentCount] BETWEEN 1 AND 48");
                table.CheckConstraint("CK_CardPurchases_TotalAmount", "[TotalAmount] > 0");
                table.ForeignKey(
                    name: "FK_CardPurchases_AspNetUsers_UserId",
                    column: x => x.UserId,
                    principalTable: "AspNetUsers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_CardPurchases_Categories_CategoryId",
                    column: x => x.CategoryId,
                    principalTable: "Categories",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_CardPurchases_CreditCards_UserId_CardId",
                    columns: x => new { x.UserId, x.CardId },
                    principalTable: "CreditCards",
                    principalColumns: new[] { "UserId", "Id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "CardInstallments",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                CardId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                PurchaseId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                InvoiceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Number = table.Column<int>(type: "int", nullable: false),
                Amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CardInstallments", x => x.Id);
                table.CheckConstraint("CK_CardInstallments_Amount", "[Amount] > 0");
                table.CheckConstraint("CK_CardInstallments_Number", "[Number] BETWEEN 1 AND 48");
                table.ForeignKey(
                    name: "FK_CardInstallments_AspNetUsers_UserId",
                    column: x => x.UserId,
                    principalTable: "AspNetUsers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_CardInstallments_CardInvoices_UserId_CardId_InvoiceId",
                    columns: x => new { x.UserId, x.CardId, x.InvoiceId },
                    principalTable: "CardInvoices",
                    principalColumns: new[] { "UserId", "CardId", "Id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_CardInstallments_CardPurchases_UserId_CardId_PurchaseId",
                    columns: x => new { x.UserId, x.CardId, x.PurchaseId },
                    principalTable: "CardPurchases",
                    principalColumns: new[] { "UserId", "CardId", "Id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "CardRefunds",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                CardId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                PurchaseId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                InvoiceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                Date = table.Column<DateOnly>(type: "date", nullable: false),
                Description = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CardRefunds", x => x.Id);
                table.CheckConstraint("CK_CardRefunds_Amount", "[Amount] > 0");
                table.ForeignKey(
                    name: "FK_CardRefunds_AspNetUsers_UserId",
                    column: x => x.UserId,
                    principalTable: "AspNetUsers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_CardRefunds_CardInvoices_UserId_CardId_InvoiceId",
                    columns: x => new { x.UserId, x.CardId, x.InvoiceId },
                    principalTable: "CardInvoices",
                    principalColumns: new[] { "UserId", "CardId", "Id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_CardRefunds_CardPurchases_UserId_CardId_PurchaseId",
                    columns: x => new { x.UserId, x.CardId, x.PurchaseId },
                    principalTable: "CardPurchases",
                    principalColumns: new[] { "UserId", "CardId", "Id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Transactions_UserId_CardInvoiceId",
            table: "Transactions",
            columns: new[] { "UserId", "CardInvoiceId" },
            filter: "[CardInvoiceId] IS NOT NULL");

        migrationBuilder.AddCheckConstraint(
            name: "CK_Transactions_CardInvoice",
            table: "Transactions",
            sql: "([Type] = 'CardPayment' AND [CardInvoiceId] IS NOT NULL AND [Status] = 'Confirmed') OR ([Type] <> 'CardPayment' AND [CardInvoiceId] IS NULL)");

        migrationBuilder.AddCheckConstraint(
            name: "CK_Transactions_Category",
            table: "Transactions",
            sql: "([Type] IN ('Income', 'Expense') AND [CategoryId] IS NOT NULL) OR ([Type] IN ('Transfer', 'Adjustment', 'CardPayment') AND [CategoryId] IS NULL)");

        migrationBuilder.AddCheckConstraint(
            name: "CK_Transactions_Type",
            table: "Transactions",
            sql: "[Type] IN ('Income', 'Expense', 'Transfer', 'Adjustment', 'CardPayment')");

        migrationBuilder.CreateIndex(
            name: "IX_CardInstallments_PurchaseId_Number",
            table: "CardInstallments",
            columns: new[] { "PurchaseId", "Number" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_CardInstallments_UserId_CardId_InvoiceId",
            table: "CardInstallments",
            columns: new[] { "UserId", "CardId", "InvoiceId" });

        migrationBuilder.CreateIndex(
            name: "IX_CardInstallments_UserId_CardId_PurchaseId",
            table: "CardInstallments",
            columns: new[] { "UserId", "CardId", "PurchaseId" });

        migrationBuilder.CreateIndex(
            name: "IX_CardInvoices_CardId_CycleMonth",
            table: "CardInvoices",
            columns: new[] { "CardId", "CycleMonth" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_CardPurchases_CategoryId",
            table: "CardPurchases",
            column: "CategoryId");

        migrationBuilder.CreateIndex(
            name: "IX_CardPurchases_UserId_CardId_Date",
            table: "CardPurchases",
            columns: new[] { "UserId", "CardId", "Date" });

        migrationBuilder.CreateIndex(
            name: "IX_CardPurchases_UserId_Date",
            table: "CardPurchases",
            columns: new[] { "UserId", "Date" });

        migrationBuilder.CreateIndex(
            name: "IX_CardRefunds_UserId_CardId_InvoiceId",
            table: "CardRefunds",
            columns: new[] { "UserId", "CardId", "InvoiceId" });

        migrationBuilder.CreateIndex(
            name: "IX_CardRefunds_UserId_CardId_PurchaseId",
            table: "CardRefunds",
            columns: new[] { "UserId", "CardId", "PurchaseId" });

        migrationBuilder.CreateIndex(
            name: "IX_CardRefunds_UserId_Date",
            table: "CardRefunds",
            columns: new[] { "UserId", "Date" });

        migrationBuilder.CreateIndex(
            name: "IX_CreditCards_UserId_Name",
            table: "CreditCards",
            columns: new[] { "UserId", "Name" },
            unique: true,
            filter: "[ArchivedAt] IS NULL");

        migrationBuilder.AddForeignKey(
            name: "FK_Transactions_CardInvoices_UserId_CardInvoiceId",
            table: "Transactions",
            columns: new[] { "UserId", "CardInvoiceId" },
            principalTable: "CardInvoices",
            principalColumns: new[] { "UserId", "Id" },
            onDelete: ReferentialAction.Restrict);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_Transactions_CardInvoices_UserId_CardInvoiceId",
            table: "Transactions");

        migrationBuilder.DropTable(
            name: "CardInstallments");

        migrationBuilder.DropTable(
            name: "CardRefunds");

        migrationBuilder.DropTable(
            name: "CardInvoices");

        migrationBuilder.DropTable(
            name: "CardPurchases");

        migrationBuilder.DropTable(
            name: "CreditCards");

        migrationBuilder.DropIndex(
            name: "IX_Transactions_UserId_CardInvoiceId",
            table: "Transactions");

        migrationBuilder.DropCheckConstraint(
            name: "CK_Transactions_CardInvoice",
            table: "Transactions");

        migrationBuilder.DropCheckConstraint(
            name: "CK_Transactions_Category",
            table: "Transactions");

        migrationBuilder.DropCheckConstraint(
            name: "CK_Transactions_Type",
            table: "Transactions");

        migrationBuilder.DropColumn(
            name: "CardInvoiceId",
            table: "Transactions");

        migrationBuilder.AddCheckConstraint(
            name: "CK_Transactions_Category",
            table: "Transactions",
            sql: "([Type] IN ('Income', 'Expense') AND [CategoryId] IS NOT NULL) OR ([Type] IN ('Transfer', 'Adjustment') AND [CategoryId] IS NULL)");

        migrationBuilder.AddCheckConstraint(
            name: "CK_Transactions_Type",
            table: "Transactions",
            sql: "[Type] IN ('Income', 'Expense', 'Transfer', 'Adjustment')");
    }
}
