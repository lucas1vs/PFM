using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace PFM.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261206030245_SeedGlobalCategories : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.InsertData(
            table: "Categories",
            columns: new[] { "Id", "ArchivedAt", "CreatedAt", "Kind", "Name", "ParentId", "UserId" },
            values: new object[,]
            {
                { new Guid("73438c82-767f-4c0f-aabe-70de8ef95fd8"), null, new DateTimeOffset(new DateTime(2026, 12, 6, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Income", "Salário", null, null },
                { new Guid("7f0650e0-706e-46b2-8629-5d18866f7ad1"), null, new DateTimeOffset(new DateTime(2026, 12, 6, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Expense", "Saúde", null, null },
                { new Guid("94ebae1f-687d-40c0-bf01-275786923448"), null, new DateTimeOffset(new DateTime(2026, 12, 6, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Expense", "Lazer", null, null },
                { new Guid("bb6d3222-97ba-400a-928c-acbe621c3882"), null, new DateTimeOffset(new DateTime(2026, 12, 6, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Expense", "Alimentação", null, null },
                { new Guid("c0edcc2a-0998-4762-a243-4fb14b6eb08e"), null, new DateTimeOffset(new DateTime(2026, 12, 6, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Income", "Renda extra", null, null },
                { new Guid("d0db2c42-7d48-4856-8134-1cdddd098fee"), null, new DateTimeOffset(new DateTime(2026, 12, 6, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Expense", "Moradia", null, null },
                { new Guid("ef2b3eb7-0f77-40e5-832d-c222632d200b"), null, new DateTimeOffset(new DateTime(2026, 12, 6, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Expense", "Transporte", null, null },
                { new Guid("f0b08fb1-b3ba-4065-b532-befb0c2ccfb4"), null, new DateTimeOffset(new DateTime(2026, 12, 6, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Expense", "Educação", null, null }
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DeleteData(
            table: "Categories",
            keyColumn: "Id",
            keyValue: new Guid("73438c82-767f-4c0f-aabe-70de8ef95fd8"));

        migrationBuilder.DeleteData(
            table: "Categories",
            keyColumn: "Id",
            keyValue: new Guid("7f0650e0-706e-46b2-8629-5d18866f7ad1"));

        migrationBuilder.DeleteData(
            table: "Categories",
            keyColumn: "Id",
            keyValue: new Guid("94ebae1f-687d-40c0-bf01-275786923448"));

        migrationBuilder.DeleteData(
            table: "Categories",
            keyColumn: "Id",
            keyValue: new Guid("bb6d3222-97ba-400a-928c-acbe621c3882"));

        migrationBuilder.DeleteData(
            table: "Categories",
            keyColumn: "Id",
            keyValue: new Guid("c0edcc2a-0998-4762-a243-4fb14b6eb08e"));

        migrationBuilder.DeleteData(
            table: "Categories",
            keyColumn: "Id",
            keyValue: new Guid("d0db2c42-7d48-4856-8134-1cdddd098fee"));

        migrationBuilder.DeleteData(
            table: "Categories",
            keyColumn: "Id",
            keyValue: new Guid("ef2b3eb7-0f77-40e5-832d-c222632d200b"));

        migrationBuilder.DeleteData(
            table: "Categories",
            keyColumn: "Id",
            keyValue: new Guid("f0b08fb1-b3ba-4065-b532-befb0c2ccfb4"));
    }
}
