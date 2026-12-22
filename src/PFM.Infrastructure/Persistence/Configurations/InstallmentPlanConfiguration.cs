using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PFM.Domain.Accounts;
using PFM.Domain.Categories;
using PFM.Domain.InstallmentPlans;
using PFM.Domain.Transactions;
using PFM.Infrastructure.Identity;

namespace PFM.Infrastructure.Persistence.Configurations;

/// <summary>
/// Parcelamentos manuais. O banco garante o mesmo dono do compromisso e da fonte (FK composta) e o <c>rowversion</c>
/// que faz a segunda operação simultânea falhar. Nada é apagado: FKs Restrict.
/// </summary>
internal sealed class InstallmentPlanConfiguration : IEntityTypeConfiguration<InstallmentPlan>
{
    public void Configure(EntityTypeBuilder<InstallmentPlan> builder)
    {
        builder.ToTable("InstallmentPlans", table =>
        {
            table.HasCheckConstraint("CK_InstallmentPlans_OriginalAmount", "[OriginalAmount] > 0");
            table.HasCheckConstraint("CK_InstallmentPlans_InstallmentCount", $"[InstallmentCount] BETWEEN 1 AND {InstallmentPlan.MaxInstallments}");
        });

        builder.HasKey(plan => plan.Id);
        builder.Property(plan => plan.Id).ValueGeneratedNever();
        builder.HasAlternateKey(plan => new { plan.UserId, plan.Id });

        builder.Property(plan => plan.Description).IsRequired().HasMaxLength(Transaction.DescriptionMaxLength);
        builder.Property(plan => plan.Notes).HasMaxLength(InstallmentPlan.NotesMaxLength);
        builder.Property<byte[]>("Version").IsRowVersion();

        builder.HasOne<AppUser>().WithMany().HasForeignKey(plan => plan.UserId).OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<FinancialSource>()
            .WithMany()
            .HasForeignKey(plan => new { plan.UserId, plan.SourceId })
            .HasPrincipalKey(source => new { source.UserId, source.Id })
            .HasConstraintName("FK_InstallmentPlans_FinancialSources_UserId_SourceId")
            .OnDelete(DeleteBehavior.Restrict);

        // Categoria pode ser global: FK simples; a visibilidade é conferida no SaveChanges.
        builder.HasOne<Category>().WithMany().HasForeignKey(plan => plan.CategoryId).OnDelete(DeleteBehavior.Restrict);
    }
}

/// <summary>Parcelas: mesmo dono do compromisso, e cada número uma vez por compromisso.</summary>
internal sealed class PlanInstallmentConfiguration : IEntityTypeConfiguration<PlanInstallment>
{
    public void Configure(EntityTypeBuilder<PlanInstallment> builder)
    {
        builder.ToTable("PlanInstallments", table =>
        {
            table.HasCheckConstraint("CK_PlanInstallments_Number", $"[Number] BETWEEN 1 AND {InstallmentPlan.MaxInstallments}");
            table.HasCheckConstraint("CK_PlanInstallments_Amount", "[Amount] > 0");
            table.HasCheckConstraint("CK_PlanInstallments_PaidBefore", "[PaidBeforeTracking] = 0 OR [CanceledAt] IS NULL");
        });

        builder.HasKey(installment => installment.Id);
        builder.Property(installment => installment.Id).ValueGeneratedNever();
        builder.HasAlternateKey(installment => new { installment.UserId, installment.PlanId, installment.Id });
        builder.Ignore(installment => installment.IsCanceled);

        builder.HasOne<AppUser>().WithMany().HasForeignKey(installment => installment.UserId).OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<InstallmentPlan>()
            .WithMany()
            .HasForeignKey(installment => new { installment.UserId, installment.PlanId })
            .HasPrincipalKey(plan => new { plan.UserId, plan.Id })
            .HasConstraintName("FK_PlanInstallments_InstallmentPlans_UserId_PlanId")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(installment => new { installment.PlanId, installment.Number }).IsUnique();
    }
}

/// <summary>Pagamentos: a parcela é do compromisso indicado, e o lançamento, do mesmo dono (FKs compostas).</summary>
internal sealed class InstallmentPaymentConfiguration : IEntityTypeConfiguration<InstallmentPayment>
{
    public void Configure(EntityTypeBuilder<InstallmentPayment> builder)
    {
        builder.ToTable("InstallmentPayments", table => table.HasCheckConstraint("CK_InstallmentPayments_SettledAmount", "[SettledAmount] > 0"));

        builder.HasKey(payment => payment.Id);
        builder.Property(payment => payment.Id).ValueGeneratedNever();

        builder.HasOne<AppUser>().WithMany().HasForeignKey(payment => payment.UserId).OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<PlanInstallment>()
            .WithMany()
            .HasForeignKey(payment => new { payment.UserId, payment.PlanId, payment.InstallmentId })
            .HasPrincipalKey(installment => new { installment.UserId, installment.PlanId, installment.Id })
            .HasConstraintName("FK_InstallmentPayments_PlanInstallments_UserId_PlanId_InstallmentId")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<Transaction>()
            .WithMany()
            .HasForeignKey(payment => new { payment.UserId, payment.TransactionId })
            .HasPrincipalKey(transaction => new { transaction.UserId, transaction.Id })
            .HasConstraintName("FK_InstallmentPayments_Transactions_UserId_TransactionId")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(payment => new { payment.TransactionId, payment.InstallmentId }).IsUnique();
    }
}

internal sealed class InstallmentChangeConfiguration : IEntityTypeConfiguration<InstallmentChange>
{
    public void Configure(EntityTypeBuilder<InstallmentChange> builder)
    {
        builder.ToTable("InstallmentChanges");

        builder.HasKey(change => change.Id);
        builder.Property(change => change.Id).ValueGeneratedNever();

        builder.HasOne<AppUser>().WithMany().HasForeignKey(change => change.UserId).OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<PlanInstallment>()
            .WithMany()
            .HasForeignKey(change => new { change.UserId, change.PlanId, change.InstallmentId })
            .HasPrincipalKey(installment => new { installment.UserId, installment.PlanId, installment.Id })
            .HasConstraintName("FK_InstallmentChanges_PlanInstallments_UserId_PlanId_InstallmentId")
            .OnDelete(DeleteBehavior.Restrict);
    }
}
