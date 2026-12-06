using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PFM.Domain.Categories;
using PFM.Infrastructure.Identity;
using PFM.Infrastructure.Persistence.Seed;

namespace PFM.Infrastructure.Persistence.Configurations;

internal sealed class CategoryConfiguration : IEntityTypeConfiguration<Category>
{
    public void Configure(EntityTypeBuilder<Category> builder)
    {
        builder.ToTable("Categories");

        builder.HasKey(category => category.Id);
        builder.Property(category => category.Id).ValueGeneratedNever();

        // Nulo = categoria global.
        builder.Property(category => category.UserId);

        builder.Property(category => category.Name)
            .IsRequired()
            .HasMaxLength(Category.NameMaxLength)
            .UseCollation(SqlCollations.CaseInsensitive);

        builder.Property(category => category.Kind)
            .IsRequired()
            .HasConversion<string>()
            .HasMaxLength(20);

        builder.Property(category => category.CreatedAt).IsRequired();
        builder.Property(category => category.ArchivedAt);

        builder.Ignore(category => category.IsArchived);
        builder.Ignore(category => category.IsGlobal);
        builder.Ignore(category => category.IsSubcategory);

        builder.HasOne<AppUser>()
            .WithMany()
            .HasForeignKey(category => category.UserId)
            .IsRequired(false)
            .OnDelete(DeleteBehavior.Restrict);

        // Subcategoria -> categoria principal (máximo de dois níveis, garantido pelo domínio).
        builder.HasOne<Category>()
            .WithMany()
            .HasForeignKey(category => category.ParentId)
            .IsRequired(false)
            .OnDelete(DeleteBehavior.Restrict);

        // Nome único por (dono, categoria principal, tipo), sem diferenciar maiúsculas (collation CI explícita na coluna).
        // HasFilter(null): no SQL Server, NULLs contam como iguais no índice único, então isso também
        // impede duas globais iguais e duas principais iguais do mesmo usuário.
        builder.HasIndex(category => new { category.UserId, category.ParentId, category.Kind, category.Name })
            .IsUnique()
            .HasFilter(null);

        // Categorias globais iniciais, versionadas por migration (ver GlobalCategorySeed).
        builder.HasData(GlobalCategorySeed.AsSeedData());
    }
}
