using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PFM.Domain.Accounts;
using PFM.Domain.Categories;
using PFM.Domain.Recurrences;
using PFM.Domain.SavingsBoxes;
using PFM.Domain.Transactions;
using PFM.Infrastructure.Identity;

namespace PFM.Infrastructure.Persistence.Configurations;

/// <summary>
/// Recorrências. O banco garante por conta própria:
/// <list type="bullet">
/// <item>Mesmo dono da recorrência e da fonte: FK composta (UserId, SourceId) para a chave alternativa
/// (UserId, Id) de FinancialSources, como nos lançamentos.</item>
/// <item>Só receita, despesa ou depósito em caixinha (com a FK composta para a caixinha do mesmo dono), valor positivo, frequência e situação válidas, data final depois da inicial.</item>
/// <item>Geração concorrente: <c>Version</c> (rowversion) protege o cursor; a segunda gravação falha inteira.</item>
/// </list>
/// A chave alternativa (UserId, Id) é o alvo da FK composta das ocorrências. Nada é apagado: FKs Restrict.
/// </summary>
internal sealed class RecurrenceConfiguration : IEntityTypeConfiguration<Recurrence>
{
    public const string VersionProperty = "Version";

    public void Configure(EntityTypeBuilder<Recurrence> builder)
    {
        builder.ToTable("Recurrences", table =>
        {
            table.HasCheckConstraint("CK_Recurrences_Type", "[Type] IN ('Income', 'Expense', 'Transfer')");
            table.HasCheckConstraint("CK_Recurrences_Target",
                "([Type] IN ('Income', 'Expense') AND [CategoryId] IS NOT NULL AND [SavingsBoxId] IS NULL) OR ([Type] = 'Transfer' AND [CategoryId] IS NULL AND [SavingsBoxId] IS NOT NULL)");
            table.HasCheckConstraint("CK_Recurrences_Frequency", "[Frequency] IN ('Daily', 'Weekly', 'Monthly', 'Yearly')");
            table.HasCheckConstraint("CK_Recurrences_Status", "[Status] IN ('Active', 'Paused', 'Ended')");
            table.HasCheckConstraint("CK_Recurrences_Amount", "[Amount] > 0");
            table.HasCheckConstraint("CK_Recurrences_EndDate", "[EndDate] IS NULL OR [EndDate] >= [StartDate]");
        });

        builder.HasKey(recurrence => recurrence.Id);
        builder.Property(recurrence => recurrence.Id).ValueGeneratedNever();
        builder.HasAlternateKey(recurrence => new { recurrence.UserId, recurrence.Id });

        builder.Property(recurrence => recurrence.UserId).IsRequired();
        builder.Property(recurrence => recurrence.Type).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(recurrence => recurrence.Frequency).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(recurrence => recurrence.Status).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(recurrence => recurrence.Amount).IsRequired();
        builder.Property(recurrence => recurrence.Description).HasMaxLength(Transaction.DescriptionMaxLength);
        builder.Property(recurrence => recurrence.StartDate).IsRequired();
        builder.Property(recurrence => recurrence.CreatedAt).IsRequired();

        builder.Property<byte[]>(VersionProperty).IsRowVersion();

        builder.HasOne<AppUser>()
            .WithMany()
            .HasForeignKey(recurrence => recurrence.UserId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<FinancialSource>()
            .WithMany()
            .HasForeignKey(recurrence => new { recurrence.UserId, recurrence.SourceId })
            .HasPrincipalKey(source => new { source.UserId, source.Id })
            .HasConstraintName("FK_Recurrences_FinancialSources_UserId_SourceId")
            .OnDelete(DeleteBehavior.Restrict);

        // Categoria pode ser global (sem dono): FK simples; a visibilidade é conferida no SaveChanges.
        builder.HasOne<Category>()
            .WithMany()
            .HasForeignKey(recurrence => recurrence.CategoryId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<SavingsBox>()
            .WithMany()
            .HasForeignKey(recurrence => new { recurrence.UserId, recurrence.SavingsBoxId })
            .HasPrincipalKey(box => new { box.UserId, box.Id })
            .HasConstraintName("FK_Recurrences_SavingsBoxes_UserId_SavingsBoxId")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(recurrence => recurrence.CategoryId);
        builder.HasIndex(recurrence => new { recurrence.UserId, recurrence.SourceId });
    }
}

/// <summary>
/// Ocorrências. O banco garante:
/// <list type="bullet">
/// <item>Mesma data nunca gerada duas vezes para a mesma recorrência (índice único RecurrenceId + ScheduledDate),
/// mesmo com duas gerações ao mesmo tempo.</item>
/// <item>Um lançamento pertence a no máximo uma ocorrência (índice único filtrado em TransactionId).</item>
/// <item>Ocorrência, recorrência e lançamento do mesmo usuário: FKs compostas (UserId, RecurrenceId) e
/// (UserId, TransactionId) para as chaves alternativas (UserId, Id) de Recurrences e Transactions.</item>
/// </list>
/// </summary>
internal sealed class RecurrenceOccurrenceConfiguration : IEntityTypeConfiguration<RecurrenceOccurrence>
{
    public const string ScheduledDateIndex = "IX_RecurrenceOccurrences_RecurrenceId_ScheduledDate";
    public const string TransactionIndex = "IX_RecurrenceOccurrences_TransactionId";

    public void Configure(EntityTypeBuilder<RecurrenceOccurrence> builder)
    {
        builder.ToTable("RecurrenceOccurrences");

        builder.HasKey(occurrence => occurrence.Id);
        builder.Property(occurrence => occurrence.Id).ValueGeneratedNever();

        builder.Property(occurrence => occurrence.UserId).IsRequired();
        builder.Property(occurrence => occurrence.ScheduledDate).IsRequired();
        builder.Property(occurrence => occurrence.CreatedAt).IsRequired();
        builder.Ignore(occurrence => occurrence.IsSkipped);

        builder.HasOne<AppUser>()
            .WithMany()
            .HasForeignKey(occurrence => occurrence.UserId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<Recurrence>()
            .WithMany()
            .HasForeignKey(occurrence => new { occurrence.UserId, occurrence.RecurrenceId })
            .HasPrincipalKey(recurrence => new { recurrence.UserId, recurrence.Id })
            .HasConstraintName("FK_RecurrenceOccurrences_Recurrences_UserId_RecurrenceId")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<Transaction>()
            .WithMany()
            .HasForeignKey(occurrence => new { occurrence.UserId, occurrence.TransactionId })
            .HasPrincipalKey(transaction => new { transaction.UserId, transaction.Id })
            .HasConstraintName("FK_RecurrenceOccurrences_Transactions_UserId_TransactionId")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(occurrence => new { occurrence.RecurrenceId, occurrence.ScheduledDate })
            .IsUnique()
            .HasDatabaseName(ScheduledDateIndex);

        builder.HasIndex(occurrence => occurrence.TransactionId)
            .IsUnique()
            .HasFilter("[TransactionId] IS NOT NULL")
            .HasDatabaseName(TransactionIndex);
    }
}
