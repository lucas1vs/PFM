using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PFM.Domain.Accounts;
using PFM.Domain.SavingsBoxes;
using PFM.Domain.Transactions;
using PFM.Infrastructure.Identity;

namespace PFM.Infrastructure.Persistence.Configurations;

/// <summary>
/// Caixinhas. Cada uma divide o id com a fonte que guarda o dinheiro dela. O banco garante o mesmo dono da fonte própria,
/// da vinculada e do saldo inicial (FKs compostas), e o <c>rowversion</c> faz a segunda operação simultânea falhar. Nada é
/// apagado: FKs Restrict. O saldo não é gravado.
/// </summary>
internal sealed class SavingsBoxConfiguration : IEntityTypeConfiguration<SavingsBox>
{
    public void Configure(EntityTypeBuilder<SavingsBox> builder)
    {
        builder.ToTable("SavingsBoxes", table =>
        {
            table.HasCheckConstraint("CK_SavingsBoxes_TargetAmount", "[TargetAmount] IS NULL OR [TargetAmount] > 0");
            table.HasCheckConstraint("CK_SavingsBoxes_LinkedSource", "[LinkedSourceId] IS NULL OR [LinkedSourceId] <> [Id]");
        });

        builder.HasKey(box => box.Id);
        builder.Property(box => box.Id).ValueGeneratedNever();
        builder.HasAlternateKey(box => new { box.UserId, box.Id });

        builder.Property(box => box.Purpose).HasMaxLength(SavingsBox.PurposeMaxLength);
        builder.Property<byte[]>("Version").IsRowVersion();

        builder.HasOne<AppUser>().WithMany().HasForeignKey(box => box.UserId).OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<FinancialSource>()
            .WithOne()
            .HasForeignKey<SavingsBox>(box => new { box.UserId, box.Id })
            .HasPrincipalKey<FinancialSource>(source => new { source.UserId, source.Id })
            .HasConstraintName("FK_SavingsBoxes_FinancialSources_UserId_Id")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<FinancialSource>()
            .WithMany()
            .HasForeignKey(box => new { box.UserId, box.LinkedSourceId })
            .HasPrincipalKey(source => new { source.UserId, source.Id })
            .HasConstraintName("FK_SavingsBoxes_FinancialSources_UserId_LinkedSourceId")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<Transaction>()
            .WithMany()
            .HasForeignKey(box => new { box.UserId, box.OpeningTransactionId })
            .HasPrincipalKey(transaction => new { transaction.UserId, transaction.Id })
            .HasConstraintName("FK_SavingsBoxes_Transactions_UserId_OpeningTransactionId")
            .OnDelete(DeleteBehavior.Restrict);
    }
}

/// <summary>Encerramentos: histórico, com no máximo um em vigor por caixinha (índice único filtrado).</summary>
internal sealed class SavingsBoxClosureConfiguration : IEntityTypeConfiguration<SavingsBoxClosure>
{
    public void Configure(EntityTypeBuilder<SavingsBoxClosure> builder)
    {
        builder.ToTable("SavingsBoxClosures");

        builder.HasKey(closure => closure.Id);
        builder.Property(closure => closure.Id).ValueGeneratedNever();

        builder.HasOne<AppUser>().WithMany().HasForeignKey(closure => closure.UserId).OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<SavingsBox>()
            .WithMany()
            .HasForeignKey(closure => new { closure.UserId, closure.SavingsBoxId })
            .HasPrincipalKey(box => new { box.UserId, box.Id })
            .HasConstraintName("FK_SavingsBoxClosures_SavingsBoxes_UserId_SavingsBoxId")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(closure => closure.SavingsBoxId).IsUnique().HasFilter("[ReopenedAt] IS NULL");
    }
}
