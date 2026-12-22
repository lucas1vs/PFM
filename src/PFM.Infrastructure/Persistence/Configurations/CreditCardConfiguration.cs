using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PFM.Domain.Categories;
using PFM.Domain.CreditCards;
using PFM.Domain.Transactions;
using PFM.Infrastructure.Identity;

namespace PFM.Infrastructure.Persistence.Configurations;

/// <summary>
/// Cartões. Nome único entre os ativos do usuário (índice filtrado, como nas fontes) e <c>Version</c> (rowversion):
/// toda compra, estorno e pagamento atualiza o cartão, então duas operações simultâneas nunca usam o mesmo limite.
/// </summary>
internal sealed class CreditCardConfiguration : IEntityTypeConfiguration<CreditCard>
{
    public void Configure(EntityTypeBuilder<CreditCard> builder)
    {
        builder.ToTable("CreditCards", table =>
        {
            table.HasCheckConstraint("CK_CreditCards_Limit", "[Limit] > 0");
            table.HasCheckConstraint("CK_CreditCards_Days", "[ClosingDay] BETWEEN 1 AND 31 AND [DueDay] BETWEEN 1 AND 31");
        });

        builder.HasKey(card => card.Id);
        builder.Property(card => card.Id).ValueGeneratedNever();
        builder.HasAlternateKey(card => new { card.UserId, card.Id });

        builder.Property(card => card.Name)
            .IsRequired()
            .HasMaxLength(CreditCard.NameMaxLength)
            .UseCollation(SqlCollations.CaseInsensitive);
        builder.Ignore(card => card.IsArchived);
        builder.Property<byte[]>("Version").IsRowVersion();

        builder.HasOne<AppUser>().WithMany().HasForeignKey(card => card.UserId).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(card => new { card.UserId, card.Name }).IsUnique().HasFilter("[ArchivedAt] IS NULL");
    }
}

/// <summary>
/// Faturas: uma por cartão e ciclo (índice único), do mesmo dono do cartão (FK composta). As chaves alternativas são
/// o alvo das FKs compostas das parcelas e estornos (com o cartão) e dos pagamentos (com o dono).
/// </summary>
internal sealed class CardInvoiceConfiguration : IEntityTypeConfiguration<CardInvoice>
{
    public const string CycleIndex = "IX_CardInvoices_CardId_CycleMonth";

    public void Configure(EntityTypeBuilder<CardInvoice> builder)
    {
        builder.ToTable("CardInvoices", table =>
        {
            table.HasCheckConstraint("CK_CardInvoices_CycleMonth", "DAY([CycleMonth]) = 1");
            table.HasCheckConstraint("CK_CardInvoices_Dates", "[StartDate] < [ClosingDate] AND [ClosingDate] <= [DueDate]");
        });

        builder.HasKey(invoice => invoice.Id);
        builder.Property(invoice => invoice.Id).ValueGeneratedNever();
        builder.HasAlternateKey(invoice => new { invoice.UserId, invoice.Id });
        builder.HasAlternateKey(invoice => new { invoice.UserId, invoice.CardId, invoice.Id });

        builder.HasOne<AppUser>().WithMany().HasForeignKey(invoice => invoice.UserId).OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<CreditCard>()
            .WithMany()
            .HasForeignKey(invoice => new { invoice.UserId, invoice.CardId })
            .HasPrincipalKey(card => new { card.UserId, card.Id })
            .HasConstraintName("FK_CardInvoices_CreditCards_UserId_CardId")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(invoice => new { invoice.CardId, invoice.CycleMonth }).IsUnique().HasDatabaseName(CycleIndex);
    }
}

/// <summary>Compras: mesmo dono do cartão (FK composta). A categoria pode ser global: FK simples, conferida no SaveChanges.</summary>
internal sealed class CardPurchaseConfiguration : IEntityTypeConfiguration<CardPurchase>
{
    public void Configure(EntityTypeBuilder<CardPurchase> builder)
    {
        builder.ToTable("CardPurchases", table =>
        {
            table.HasCheckConstraint("CK_CardPurchases_TotalAmount", "[TotalAmount] > 0");
            table.HasCheckConstraint("CK_CardPurchases_InstallmentCount", $"[InstallmentCount] BETWEEN 1 AND {CardPurchase.MaxInstallments}");
        });

        builder.HasKey(purchase => purchase.Id);
        builder.Property(purchase => purchase.Id).ValueGeneratedNever();
        builder.HasAlternateKey(purchase => new { purchase.UserId, purchase.CardId, purchase.Id });

        builder.Property(purchase => purchase.Description).IsRequired().HasMaxLength(Transaction.DescriptionMaxLength);
        builder.Property<byte[]>("Version").IsRowVersion();

        builder.HasOne<AppUser>().WithMany().HasForeignKey(purchase => purchase.UserId).OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<CreditCard>()
            .WithMany()
            .HasForeignKey(purchase => new { purchase.UserId, purchase.CardId })
            .HasPrincipalKey(card => new { card.UserId, card.Id })
            .HasConstraintName("FK_CardPurchases_CreditCards_UserId_CardId")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<Category>().WithMany().HasForeignKey(purchase => purchase.CategoryId).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(purchase => purchase.CategoryId);
        builder.HasIndex(purchase => new { purchase.UserId, purchase.Date }); // resumo mensal
        builder.HasIndex(purchase => new { purchase.UserId, purchase.CardId, purchase.Date });
    }
}

/// <summary>
/// Parcelas: FKs compostas com o cartão garantem que a compra e a fatura são do mesmo dono e do mesmo cartão; cada
/// número de parcela existe uma vez por compra.
/// </summary>
internal sealed class CardInstallmentConfiguration : IEntityTypeConfiguration<CardInstallment>
{
    public void Configure(EntityTypeBuilder<CardInstallment> builder)
    {
        builder.ToTable("CardInstallments", table =>
        {
            table.HasCheckConstraint("CK_CardInstallments_Number", $"[Number] BETWEEN 1 AND {CardPurchase.MaxInstallments}");
            table.HasCheckConstraint("CK_CardInstallments_Amount", "[Amount] > 0");
        });

        builder.HasKey(installment => installment.Id);
        builder.Property(installment => installment.Id).ValueGeneratedNever();

        builder.HasOne<AppUser>().WithMany().HasForeignKey(installment => installment.UserId).OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<CardPurchase>()
            .WithMany()
            .HasForeignKey(installment => new { installment.UserId, installment.CardId, installment.PurchaseId })
            .HasPrincipalKey(purchase => new { purchase.UserId, purchase.CardId, purchase.Id })
            .HasConstraintName("FK_CardInstallments_CardPurchases_UserId_CardId_PurchaseId")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<CardInvoice>()
            .WithMany()
            .HasForeignKey(installment => new { installment.UserId, installment.CardId, installment.InvoiceId })
            .HasPrincipalKey(invoice => new { invoice.UserId, invoice.CardId, invoice.Id })
            .HasConstraintName("FK_CardInstallments_CardInvoices_UserId_CardId_InvoiceId")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(installment => new { installment.PurchaseId, installment.Number }).IsUnique();
    }
}

/// <summary>Estornos de compra: as mesmas garantias das parcelas.</summary>
internal sealed class CardRefundConfiguration : IEntityTypeConfiguration<CardRefund>
{
    public void Configure(EntityTypeBuilder<CardRefund> builder)
    {
        builder.ToTable("CardRefunds", table => table.HasCheckConstraint("CK_CardRefunds_Amount", "[Amount] > 0"));

        builder.HasKey(refund => refund.Id);
        builder.Property(refund => refund.Id).ValueGeneratedNever();
        builder.Property(refund => refund.Description).HasMaxLength(Transaction.DescriptionMaxLength);

        builder.HasOne<AppUser>().WithMany().HasForeignKey(refund => refund.UserId).OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<CardPurchase>()
            .WithMany()
            .HasForeignKey(refund => new { refund.UserId, refund.CardId, refund.PurchaseId })
            .HasPrincipalKey(purchase => new { purchase.UserId, purchase.CardId, purchase.Id })
            .HasConstraintName("FK_CardRefunds_CardPurchases_UserId_CardId_PurchaseId")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<CardInvoice>()
            .WithMany()
            .HasForeignKey(refund => new { refund.UserId, refund.CardId, refund.InvoiceId })
            .HasPrincipalKey(invoice => new { invoice.UserId, invoice.CardId, invoice.Id })
            .HasConstraintName("FK_CardRefunds_CardInvoices_UserId_CardId_InvoiceId")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(refund => new { refund.UserId, refund.Date }); // resumo mensal
    }
}
