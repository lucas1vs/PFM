using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PFM.Domain.Accounts;
using PFM.Domain.Categories;
using PFM.Domain.CreditCards;
using PFM.Domain.Transactions;
using PFM.Infrastructure.Identity;

namespace PFM.Infrastructure.Persistence.Configurations;

/// <summary>
/// Lançamentos. Além das regras do domínio, o banco garante por conta própria:
/// <list type="bullet">
/// <item>Mesmo dono do lançamento e da fonte (e do destino): FK composta (UserId, SourceId) para a chave
/// alternativa (UserId, Id) de FinancialSources. Um lançamento nunca aponta para a fonte de outro usuário.</item>
/// <item>Mesmo dono do pagamento e da fatura: FK composta (UserId, CardInvoiceId).</item>
/// <item>Formato de cada tipo (check constraints): valor, categoria e destino coerentes com o tipo e a situação.</item>
/// <item>Cada lançamento estornado no máximo uma vez (índice único filtrado em ReversalOfId).</item>
/// <item>Edição concorrente: <c>Version</c> (rowversion) como token de concorrência; a segunda gravação falha.</item>
/// </list>
/// Nada é apagado: todas as FKs são Restrict.
/// </summary>
internal sealed class TransactionConfiguration : IEntityTypeConfiguration<Transaction>
{
    public const string VersionProperty = "Version";

    public void Configure(EntityTypeBuilder<Transaction> builder)
    {
        builder.ToTable("Transactions", table =>
        {
            table.HasCheckConstraint("CK_Transactions_Type", "[Type] IN ('Income', 'Expense', 'Transfer', 'Adjustment', 'CardPayment')");
            table.HasCheckConstraint("CK_Transactions_Status", "[Status] IN ('Pending', 'Confirmed', 'Canceled')");
            table.HasCheckConstraint("CK_Transactions_Amount",
                "([Type] = 'Adjustment' AND [Amount] <> 0) OR ([Type] <> 'Adjustment' AND [Amount] > 0)");
            table.HasCheckConstraint("CK_Transactions_Category",
                "([Type] IN ('Income', 'Expense') AND [CategoryId] IS NOT NULL) OR ([Type] IN ('Transfer', 'Adjustment', 'CardPayment') AND [CategoryId] IS NULL)");
            table.HasCheckConstraint("CK_Transactions_Destination",
                "([Type] = 'Transfer' AND [DestinationSourceId] IS NOT NULL AND [DestinationSourceId] <> [SourceId]) OR ([Type] <> 'Transfer' AND [DestinationSourceId] IS NULL)");
            table.HasCheckConstraint("CK_Transactions_StatusDates",
                "([Status] = 'Pending' AND [ConfirmedAt] IS NULL AND [CanceledAt] IS NULL) OR ([Status] = 'Confirmed' AND [ConfirmedAt] IS NOT NULL AND [CanceledAt] IS NULL) OR ([Status] = 'Canceled' AND [ConfirmedAt] IS NULL AND [CanceledAt] IS NOT NULL)");
            table.HasCheckConstraint("CK_Transactions_Reversal",
                "([ReversalOfId] IS NULL OR ([Status] = 'Confirmed' AND [ReversedAt] IS NULL)) AND ([ReversedAt] IS NULL OR [Status] = 'Confirmed')");

            // Todo pagamento de fatura tem fatura e é confirmado; nenhum outro lançamento tem fatura.
            table.HasCheckConstraint("CK_Transactions_CardInvoice",
                "([Type] = 'CardPayment' AND [CardInvoiceId] IS NOT NULL AND [Status] = 'Confirmed') OR ([Type] <> 'CardPayment' AND [CardInvoiceId] IS NULL)");
        });

        builder.HasKey(transaction => transaction.Id);
        builder.Property(transaction => transaction.Id).ValueGeneratedNever();

        builder.Property(transaction => transaction.UserId).IsRequired();
        builder.Property(transaction => transaction.Type).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(transaction => transaction.Status).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(transaction => transaction.Amount).IsRequired();
        builder.Property(transaction => transaction.Date).IsRequired();
        builder.Property(transaction => transaction.Description).HasMaxLength(Transaction.DescriptionMaxLength);
        builder.Property(transaction => transaction.CreatedAt).IsRequired();
        builder.Ignore(transaction => transaction.IsReversal);
        builder.Ignore(transaction => transaction.IsReversed);

        // rowversion: o SQL Server troca a cada UPDATE; o EF o usa no WHERE e detecta gravação concorrente.
        builder.Property<byte[]>(VersionProperty).IsRowVersion();

        builder.HasOne<AppUser>()
            .WithMany()
            .HasForeignKey(transaction => transaction.UserId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<FinancialSource>()
            .WithMany()
            .HasForeignKey(transaction => new { transaction.UserId, transaction.SourceId })
            .HasPrincipalKey(source => new { source.UserId, source.Id })
            .HasConstraintName("FK_Transactions_FinancialSources_UserId_SourceId")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<FinancialSource>()
            .WithMany()
            .HasForeignKey(transaction => new { transaction.UserId, transaction.DestinationSourceId })
            .HasPrincipalKey(source => new { source.UserId, source.Id })
            .HasConstraintName("FK_Transactions_FinancialSources_UserId_DestinationSourceId")
            .OnDelete(DeleteBehavior.Restrict);

        // Categoria pode ser global (sem dono): a FK é simples; a visibilidade é conferida no SaveChanges.
        builder.HasOne<Category>()
            .WithMany()
            .HasForeignKey(transaction => transaction.CategoryId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<Transaction>()
            .WithOne()
            .HasForeignKey<Transaction>(transaction => transaction.ReversalOfId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<CardInvoice>()
            .WithMany()
            .HasForeignKey(transaction => new { transaction.UserId, transaction.CardInvoiceId })
            .HasPrincipalKey(invoice => new { invoice.UserId, invoice.Id })
            .HasConstraintName("FK_Transactions_CardInvoices_UserId_CardInvoiceId")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(transaction => new { transaction.UserId, transaction.CardInvoiceId })
            .HasFilter("[CardInvoiceId] IS NOT NULL");

        // Extrato e saldo: por usuário e data, e por fonte (origem e destino).
        builder.HasIndex(transaction => new { transaction.UserId, transaction.Date });
        builder.HasIndex(transaction => new { transaction.UserId, transaction.SourceId, transaction.Status });
        builder.HasIndex(transaction => new { transaction.UserId, transaction.DestinationSourceId, transaction.Status })
            .HasFilter("[DestinationSourceId] IS NOT NULL");
        builder.HasIndex(transaction => transaction.CategoryId);
    }
}
