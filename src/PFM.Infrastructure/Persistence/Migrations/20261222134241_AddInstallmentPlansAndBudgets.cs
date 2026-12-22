using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PFM.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261222134241_AddInstallmentPlansAndBudgets : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "Budgets",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Month = table.Column<DateOnly>(type: "date", nullable: false),
                FixedIncome = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                IncomeFixedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                ClosedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                OperationCount = table.Column<int>(type: "int", nullable: false),
                Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: true),
                CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Budgets", x => x.Id);
                table.UniqueConstraint("AK_Budgets_UserId_Id", x => new { x.UserId, x.Id });
                table.CheckConstraint("CK_Budgets_FixedIncome", "([FixedIncome] IS NULL AND [IncomeFixedAt] IS NULL) OR ([FixedIncome] > 0 AND [IncomeFixedAt] IS NOT NULL)");
                table.CheckConstraint("CK_Budgets_Month", "DAY([Month]) = 1");
                table.ForeignKey(
                    name: "FK_Budgets_AspNetUsers_UserId",
                    column: x => x.UserId,
                    principalTable: "AspNetUsers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "InstallmentPlans",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Description = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                Notes = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                OriginalAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                InstallmentCount = table.Column<int>(type: "int", nullable: false),
                FirstDueDate = table.Column<DateOnly>(type: "date", nullable: false),
                CategoryId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                SourceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                OperationCount = table.Column<int>(type: "int", nullable: false),
                Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: true),
                CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_InstallmentPlans", x => x.Id);
                table.UniqueConstraint("AK_InstallmentPlans_UserId_Id", x => new { x.UserId, x.Id });
                table.CheckConstraint("CK_InstallmentPlans_InstallmentCount", "[InstallmentCount] BETWEEN 1 AND 48");
                table.CheckConstraint("CK_InstallmentPlans_OriginalAmount", "[OriginalAmount] > 0");
                table.ForeignKey(
                    name: "FK_InstallmentPlans_AspNetUsers_UserId",
                    column: x => x.UserId,
                    principalTable: "AspNetUsers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_InstallmentPlans_Categories_CategoryId",
                    column: x => x.CategoryId,
                    principalTable: "Categories",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_InstallmentPlans_FinancialSources_UserId_SourceId",
                    columns: x => new { x.UserId, x.SourceId },
                    principalTable: "FinancialSources",
                    principalColumns: new[] { "UserId", "Id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "BudgetClosures",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                BudgetId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Income = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                ReopenedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_BudgetClosures", x => x.Id);
                table.UniqueConstraint("AK_BudgetClosures_UserId_Id", x => new { x.UserId, x.Id });
                table.ForeignKey(
                    name: "FK_BudgetClosures_AspNetUsers_UserId",
                    column: x => x.UserId,
                    principalTable: "AspNetUsers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_BudgetClosures_Budgets_UserId_BudgetId",
                    columns: x => new { x.UserId, x.BudgetId },
                    principalTable: "Budgets",
                    principalColumns: new[] { "UserId", "Id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "BudgetItems",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                BudgetId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                CategoryId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Percent = table.Column<decimal>(type: "decimal(5,2)", precision: 5, scale: 2, nullable: true),
                FixedAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: true),
                CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_BudgetItems", x => x.Id);
                table.CheckConstraint("CK_BudgetItems_Limit", "([Percent] > 0 AND [Percent] <= 100 AND [FixedAmount] IS NULL) OR ([Percent] IS NULL AND [FixedAmount] > 0)");
                table.ForeignKey(
                    name: "FK_BudgetItems_AspNetUsers_UserId",
                    column: x => x.UserId,
                    principalTable: "AspNetUsers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_BudgetItems_Budgets_UserId_BudgetId",
                    columns: x => new { x.UserId, x.BudgetId },
                    principalTable: "Budgets",
                    principalColumns: new[] { "UserId", "Id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_BudgetItems_Categories_CategoryId",
                    column: x => x.CategoryId,
                    principalTable: "Categories",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "PlanInstallments",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                PlanId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Number = table.Column<int>(type: "int", nullable: false),
                Amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                DueDate = table.Column<DateOnly>(type: "date", nullable: false),
                PaidBeforeTracking = table.Column<bool>(type: "bit", nullable: false),
                CanceledAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PlanInstallments", x => x.Id);
                table.UniqueConstraint("AK_PlanInstallments_UserId_PlanId_Id", x => new { x.UserId, x.PlanId, x.Id });
                table.CheckConstraint("CK_PlanInstallments_Amount", "[Amount] > 0");
                table.CheckConstraint("CK_PlanInstallments_Number", "[Number] BETWEEN 1 AND 48");
                table.CheckConstraint("CK_PlanInstallments_PaidBefore", "[PaidBeforeTracking] = 0 OR [CanceledAt] IS NULL");
                table.ForeignKey(
                    name: "FK_PlanInstallments_AspNetUsers_UserId",
                    column: x => x.UserId,
                    principalTable: "AspNetUsers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_PlanInstallments_InstallmentPlans_UserId_PlanId",
                    columns: x => new { x.UserId, x.PlanId },
                    principalTable: "InstallmentPlans",
                    principalColumns: new[] { "UserId", "Id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "BudgetClosureItems",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ClosureId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                CategoryId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Percent = table.Column<decimal>(type: "decimal(5,2)", precision: 5, scale: 2, nullable: true),
                FixedAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                Limit = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_BudgetClosureItems", x => x.Id);
                table.ForeignKey(
                    name: "FK_BudgetClosureItems_AspNetUsers_UserId",
                    column: x => x.UserId,
                    principalTable: "AspNetUsers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_BudgetClosureItems_BudgetClosures_UserId_ClosureId",
                    columns: x => new { x.UserId, x.ClosureId },
                    principalTable: "BudgetClosures",
                    principalColumns: new[] { "UserId", "Id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_BudgetClosureItems_Categories_CategoryId",
                    column: x => x.CategoryId,
                    principalTable: "Categories",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "InstallmentChanges",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                PlanId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                InstallmentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                PreviousAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                NewAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                PreviousDueDate = table.Column<DateOnly>(type: "date", nullable: false),
                NewDueDate = table.Column<DateOnly>(type: "date", nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_InstallmentChanges", x => x.Id);
                table.ForeignKey(
                    name: "FK_InstallmentChanges_AspNetUsers_UserId",
                    column: x => x.UserId,
                    principalTable: "AspNetUsers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_InstallmentChanges_PlanInstallments_UserId_PlanId_InstallmentId",
                    columns: x => new { x.UserId, x.PlanId, x.InstallmentId },
                    principalTable: "PlanInstallments",
                    principalColumns: new[] { "UserId", "PlanId", "Id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "InstallmentPayments",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                PlanId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                InstallmentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                TransactionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                SettledAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                IsPayoff = table.Column<bool>(type: "bit", nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_InstallmentPayments", x => x.Id);
                table.CheckConstraint("CK_InstallmentPayments_SettledAmount", "[SettledAmount] > 0");
                table.ForeignKey(
                    name: "FK_InstallmentPayments_AspNetUsers_UserId",
                    column: x => x.UserId,
                    principalTable: "AspNetUsers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_InstallmentPayments_PlanInstallments_UserId_PlanId_InstallmentId",
                    columns: x => new { x.UserId, x.PlanId, x.InstallmentId },
                    principalTable: "PlanInstallments",
                    principalColumns: new[] { "UserId", "PlanId", "Id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_InstallmentPayments_Transactions_UserId_TransactionId",
                    columns: x => new { x.UserId, x.TransactionId },
                    principalTable: "Transactions",
                    principalColumns: new[] { "UserId", "Id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_BudgetClosureItems_CategoryId",
            table: "BudgetClosureItems",
            column: "CategoryId");

        migrationBuilder.CreateIndex(
            name: "IX_BudgetClosureItems_ClosureId_CategoryId",
            table: "BudgetClosureItems",
            columns: new[] { "ClosureId", "CategoryId" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_BudgetClosureItems_UserId_ClosureId",
            table: "BudgetClosureItems",
            columns: new[] { "UserId", "ClosureId" });

        migrationBuilder.CreateIndex(
            name: "IX_BudgetClosures_BudgetId",
            table: "BudgetClosures",
            column: "BudgetId",
            unique: true,
            filter: "[ReopenedAt] IS NULL");

        migrationBuilder.CreateIndex(
            name: "IX_BudgetClosures_UserId_BudgetId",
            table: "BudgetClosures",
            columns: new[] { "UserId", "BudgetId" });

        migrationBuilder.CreateIndex(
            name: "IX_BudgetItems_BudgetId_CategoryId",
            table: "BudgetItems",
            columns: new[] { "BudgetId", "CategoryId" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_BudgetItems_CategoryId",
            table: "BudgetItems",
            column: "CategoryId");

        migrationBuilder.CreateIndex(
            name: "IX_BudgetItems_UserId_BudgetId",
            table: "BudgetItems",
            columns: new[] { "UserId", "BudgetId" });

        migrationBuilder.CreateIndex(
            name: "IX_Budgets_UserId_Month",
            table: "Budgets",
            columns: new[] { "UserId", "Month" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_InstallmentChanges_UserId_PlanId_InstallmentId",
            table: "InstallmentChanges",
            columns: new[] { "UserId", "PlanId", "InstallmentId" });

        migrationBuilder.CreateIndex(
            name: "IX_InstallmentPayments_TransactionId_InstallmentId",
            table: "InstallmentPayments",
            columns: new[] { "TransactionId", "InstallmentId" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_InstallmentPayments_UserId_PlanId_InstallmentId",
            table: "InstallmentPayments",
            columns: new[] { "UserId", "PlanId", "InstallmentId" });

        migrationBuilder.CreateIndex(
            name: "IX_InstallmentPayments_UserId_TransactionId",
            table: "InstallmentPayments",
            columns: new[] { "UserId", "TransactionId" });

        migrationBuilder.CreateIndex(
            name: "IX_InstallmentPlans_CategoryId",
            table: "InstallmentPlans",
            column: "CategoryId");

        migrationBuilder.CreateIndex(
            name: "IX_InstallmentPlans_UserId_SourceId",
            table: "InstallmentPlans",
            columns: new[] { "UserId", "SourceId" });

        migrationBuilder.CreateIndex(
            name: "IX_PlanInstallments_PlanId_Number",
            table: "PlanInstallments",
            columns: new[] { "PlanId", "Number" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "BudgetClosureItems");

        migrationBuilder.DropTable(
            name: "BudgetItems");

        migrationBuilder.DropTable(
            name: "InstallmentChanges");

        migrationBuilder.DropTable(
            name: "InstallmentPayments");

        migrationBuilder.DropTable(
            name: "BudgetClosures");

        migrationBuilder.DropTable(
            name: "PlanInstallments");

        migrationBuilder.DropTable(
            name: "Budgets");

        migrationBuilder.DropTable(
            name: "InstallmentPlans");
    }
}
