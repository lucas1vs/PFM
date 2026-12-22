using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PFM.Domain.Budgets;
using PFM.Domain.Categories;
using PFM.Infrastructure.Identity;

namespace PFM.Infrastructure.Persistence.Configurations;

/// <summary>Orçamentos: um por usuário e mês (índice único), com <c>rowversion</c> contra alteração simultânea.</summary>
internal sealed class BudgetConfiguration : IEntityTypeConfiguration<Budget>
{
    public void Configure(EntityTypeBuilder<Budget> builder)
    {
        builder.ToTable("Budgets", table =>
        {
            table.HasCheckConstraint("CK_Budgets_Month", "DAY([Month]) = 1");
            table.HasCheckConstraint("CK_Budgets_FixedIncome",
                "([FixedIncome] IS NULL AND [IncomeFixedAt] IS NULL) OR ([FixedIncome] > 0 AND [IncomeFixedAt] IS NOT NULL)");
        });

        builder.HasKey(budget => budget.Id);
        builder.Property(budget => budget.Id).ValueGeneratedNever();
        builder.HasAlternateKey(budget => new { budget.UserId, budget.Id });
        builder.Ignore(budget => budget.IsClosed);
        builder.Property<byte[]>("Version").IsRowVersion();

        builder.HasOne<AppUser>().WithMany().HasForeignKey(budget => budget.UserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(budget => new { budget.UserId, budget.Month }).IsUnique();
    }
}

/// <summary>
/// Limites: um por categoria e mês (índice único), percentual ou valor fixo, nunca os dois (check). São a única parte
/// que se apaga: a distribuição de um mês aberto é substituída inteira.
/// </summary>
internal sealed class BudgetItemConfiguration : IEntityTypeConfiguration<BudgetItem>
{
    public void Configure(EntityTypeBuilder<BudgetItem> builder)
    {
        builder.ToTable("BudgetItems", table => table.HasCheckConstraint("CK_BudgetItems_Limit",
            "([Percent] > 0 AND [Percent] <= 100 AND [FixedAmount] IS NULL) OR ([Percent] IS NULL AND [FixedAmount] > 0)"));

        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id).ValueGeneratedNever();
        builder.Property(item => item.Percent).HasPrecision(5, 2);

        // Duas trocas simultâneas da distribuição apagam os mesmos itens: com a versão, a segunda é 409, e não 404.
        builder.Property<byte[]>("Version").IsRowVersion();

        builder.HasOne<AppUser>().WithMany().HasForeignKey(item => item.UserId).OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<Budget>()
            .WithMany()
            .HasForeignKey(item => new { item.UserId, item.BudgetId })
            .HasPrincipalKey(budget => new { budget.UserId, budget.Id })
            .HasConstraintName("FK_BudgetItems_Budgets_UserId_BudgetId")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<Category>().WithMany().HasForeignKey(item => item.CategoryId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(item => new { item.BudgetId, item.CategoryId }).IsUnique();
    }
}

/// <summary>Fechamentos: histórico, com no máximo um em vigor por orçamento (índice único filtrado).</summary>
internal sealed class BudgetClosureConfiguration : IEntityTypeConfiguration<BudgetClosure>
{
    public void Configure(EntityTypeBuilder<BudgetClosure> builder)
    {
        builder.ToTable("BudgetClosures");

        builder.HasKey(closure => closure.Id);
        builder.Property(closure => closure.Id).ValueGeneratedNever();
        builder.HasAlternateKey(closure => new { closure.UserId, closure.Id });

        builder.HasOne<AppUser>().WithMany().HasForeignKey(closure => closure.UserId).OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<Budget>()
            .WithMany()
            .HasForeignKey(closure => new { closure.UserId, closure.BudgetId })
            .HasPrincipalKey(budget => new { budget.UserId, budget.Id })
            .HasConstraintName("FK_BudgetClosures_Budgets_UserId_BudgetId")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(closure => closure.BudgetId).IsUnique().HasFilter("[ReopenedAt] IS NULL");
    }
}

internal sealed class BudgetClosureItemConfiguration : IEntityTypeConfiguration<BudgetClosureItem>
{
    public void Configure(EntityTypeBuilder<BudgetClosureItem> builder)
    {
        builder.ToTable("BudgetClosureItems");

        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id).ValueGeneratedNever();
        builder.Property(item => item.Percent).HasPrecision(5, 2);

        builder.HasOne<AppUser>().WithMany().HasForeignKey(item => item.UserId).OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<BudgetClosure>()
            .WithMany()
            .HasForeignKey(item => new { item.UserId, item.ClosureId })
            .HasPrincipalKey(closure => new { closure.UserId, closure.Id })
            .HasConstraintName("FK_BudgetClosureItems_BudgetClosures_UserId_ClosureId")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<Category>().WithMany().HasForeignKey(item => item.CategoryId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(item => new { item.ClosureId, item.CategoryId }).IsUnique();
    }
}
