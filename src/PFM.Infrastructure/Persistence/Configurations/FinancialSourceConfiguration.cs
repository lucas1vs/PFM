using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PFM.Domain.Accounts;
using PFM.Infrastructure.Identity;

namespace PFM.Infrastructure.Persistence.Configurations;

internal sealed class FinancialSourceConfiguration : IEntityTypeConfiguration<FinancialSource>
{
    public void Configure(EntityTypeBuilder<FinancialSource> builder)
    {
        builder.ToTable("FinancialSources");

        builder.HasKey(source => source.Id);
        builder.Property(source => source.Id).ValueGeneratedNever();

        builder.Property(source => source.UserId).IsRequired();

        builder.Property(source => source.Name)
            .IsRequired()
            .HasMaxLength(FinancialSource.NameMaxLength)
            .UseCollation(SqlCollations.CaseInsensitive);

        builder.Property(source => source.Type)
            .IsRequired()
            .HasConversion<string>()
            .HasMaxLength(30);

        builder.Property(source => source.CreatedAt).IsRequired();
        builder.Property(source => source.ArchivedAt);
        builder.Ignore(source => source.IsArchived);
        builder.Ignore(source => source.IsSavingsBox);

        // Fontes nunca são apagadas; o usuário também não (sem cascade).
        builder.HasOne<AppUser>()
            .WithMany()
            .HasForeignKey(source => source.UserId)
            .OnDelete(DeleteBehavior.Restrict);

        // Nome único entre as fontes ATIVAS do usuário, sem diferenciar maiúsculas (collation CI explícita na
        // coluna). Arquivar libera o nome (decisão de 12/12); reativar exige que ele esteja livre.
        builder.HasIndex(source => new { source.UserId, source.Name })
            .IsUnique()
            .HasFilter("[ArchivedAt] IS NULL");
    }
}
