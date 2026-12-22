using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PFM.Domain.NetWorth;
using PFM.Infrastructure.Identity;

namespace PFM.Infrastructure.Persistence.Configurations;

/// <summary>Registros mensais do patrimônio: um por usuário e mês (índice único), com <c>rowversion</c> contra correção simultânea.</summary>
internal sealed class NetWorthSnapshotConfiguration : IEntityTypeConfiguration<NetWorthSnapshot>
{
    public void Configure(EntityTypeBuilder<NetWorthSnapshot> builder)
    {
        builder.ToTable("NetWorthSnapshots", table =>
        {
            table.HasCheckConstraint("CK_NetWorthSnapshots_Month", "DAY([Month]) = 1");
            table.HasCheckConstraint("CK_NetWorthSnapshots_Totals", TotalsCheck);
        });

        builder.HasKey(snapshot => snapshot.Id);
        builder.Property(snapshot => snapshot.Id).ValueGeneratedNever();
        builder.HasAlternateKey(snapshot => new { snapshot.UserId, snapshot.Id });
        builder.Property<byte[]>("Version").IsRowVersion();

        builder.HasOne<AppUser>().WithMany().HasForeignKey(snapshot => snapshot.UserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(snapshot => new { snapshot.UserId, snapshot.Month }).IsUnique();
    }

    /// <summary>Os consolidados são a soma dos grupos, e nenhum grupo é negativo.</summary>
    internal const string TotalsCheck =
        "[GeneralMoney] >= 0 AND [Benefits] >= 0 AND [SavingsBoxes] >= 0 AND [CardCredits] >= 0 "
        + "AND [CreditCards] >= 0 AND [InstallmentPlans] >= 0 AND [OtherObligations] >= 0 "
        + "AND [TotalAssets] = [GeneralMoney] + [Benefits] + [SavingsBoxes] + [CardCredits] "
        + "AND [TotalLiabilities] = [CreditCards] + [InstallmentPlans] + [OtherObligations] "
        + "AND [NetWorth] = [TotalAssets] - [TotalLiabilities]";
}

/// <summary>Correções: histórico numerado de cada registro.</summary>
internal sealed class NetWorthCorrectionConfiguration : IEntityTypeConfiguration<NetWorthCorrection>
{
    public void Configure(EntityTypeBuilder<NetWorthCorrection> builder)
    {
        builder.ToTable("NetWorthCorrections", table =>
        {
            table.HasCheckConstraint("CK_NetWorthCorrections_Number", "[Number] >= 1");
            table.HasCheckConstraint("CK_NetWorthCorrections_Totals", NetWorthSnapshotConfiguration.TotalsCheck);
        });

        builder.HasKey(correction => correction.Id);
        builder.Property(correction => correction.Id).ValueGeneratedNever();
        builder.Property(correction => correction.Reason).HasMaxLength(NetWorthCorrection.ReasonMaxLength);

        builder.HasOne<AppUser>().WithMany().HasForeignKey(correction => correction.UserId).OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<NetWorthSnapshot>()
            .WithMany()
            .HasForeignKey(correction => new { correction.UserId, correction.SnapshotId })
            .HasPrincipalKey(snapshot => new { snapshot.UserId, snapshot.Id })
            .HasConstraintName("FK_NetWorthCorrections_NetWorthSnapshots_UserId_SnapshotId")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(correction => new { correction.SnapshotId, correction.Number }).IsUnique();
    }
}
