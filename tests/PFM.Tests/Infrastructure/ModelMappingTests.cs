using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using PFM.Domain.Accounts;
using PFM.Domain.Categories;
using PFM.Domain.Common;
using PFM.Infrastructure.Identity;
using PFM.Infrastructure.Persistence;

namespace PFM.Tests.Infrastructure;

/// <summary>
/// Verifica o modelo do EF Core sem abrir conexão com o banco.
/// </summary>
public sealed class ModelMappingTests
{
    private static IModel BuildModel()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer("Server=localhost,1;Database=PFM_Fake;User Id=x;Password=x;TrustServerCertificate=True")
            .Options;
        using var context = new AppDbContext(options, new FakeCurrentUser());
        return context.GetService<IDesignTimeModel>().Model;
    }

    private static IEntityType Entity<T>() =>
        BuildModel().FindEntityType(typeof(T)) ?? throw new InvalidOperationException($"{typeof(T).Name} não mapeada.");

    [Fact]
    public void FinancialSource_TabelaEChave()
    {
        var entity = Entity<FinancialSource>();

        Assert.Equal("FinancialSources", entity.GetTableName());
        var key = Assert.Single(entity.FindPrimaryKey()!.Properties);
        Assert.Equal(nameof(FinancialSource.Id), key.Name);
        Assert.Equal(Microsoft.EntityFrameworkCore.Metadata.ValueGenerated.Never, key.ValueGenerated);
    }

    [Fact]
    public void FinancialSource_NomeObrigatorioCom100Caracteres()
    {
        var name = Entity<FinancialSource>().FindProperty(nameof(FinancialSource.Name))!;

        Assert.False(name.IsNullable);
        Assert.Equal(FinancialSource.NameMaxLength, name.GetMaxLength());
    }

    [Fact]
    public void FinancialSource_TipoGravadoComoTexto()
    {
        var type = Entity<FinancialSource>().FindProperty(nameof(FinancialSource.Type))!;

        Assert.Equal(typeof(string), type.GetTypeMapping().Converter?.ProviderClrType);
        Assert.Equal(30, type.GetMaxLength());
    }

    [Fact]
    public void FinancialSource_IsArchivedNaoViraColuna()
    {
        Assert.Null(Entity<FinancialSource>().FindProperty(nameof(FinancialSource.IsArchived)));
    }

    [Fact]
    public void FinancialSource_PertenceAoUsuarioSemCascade()
    {
        var foreignKey = Assert.Single(Entity<FinancialSource>().GetForeignKeys());

        Assert.Equal(typeof(AppUser), foreignKey.PrincipalEntityType.ClrType);
        Assert.Equal(nameof(FinancialSource.UserId), Assert.Single(foreignKey.Properties).Name);
        Assert.Equal(DeleteBehavior.Restrict, foreignKey.DeleteBehavior);
    }

    [Fact]
    public void FinancialSource_NomeUnicoPorUsuario()
    {
        var index = Assert.Single(Entity<FinancialSource>().GetIndexes(), i => i.IsUnique);

        Assert.Equal(
            [nameof(FinancialSource.UserId), nameof(FinancialSource.Name)],
            index.Properties.Select(p => p.Name));
    }

    [Fact]
    public void FinancialSource_TemFiltroDeIsolamentoPorUsuario()
    {
        var filter = Entity<FinancialSource>().FindDeclaredQueryFilter(AppDbContext.UserIsolationFilter);

        Assert.NotNull(filter);
    }

    [Fact]
    public void NenhumaRelacaoDoDominioUsaCascade()
    {
        var cascades = BuildModel().GetEntityTypes()
            .Where(e => e.ClrType.Namespace?.StartsWith("PFM.Domain", StringComparison.Ordinal) == true)
            .SelectMany(e => e.GetForeignKeys())
            .Where(fk => fk.DeleteBehavior == DeleteBehavior.Cascade)
            .Select(fk => fk.DeclaringEntityType.DisplayName());

        Assert.Empty(cascades);
    }

    [Fact]
    public void TodaEntidadeDeUsuario_TemFiltroDeIsolamentoEUserIdComoTokenDeConcorrencia()
    {
        var ownedTypes = BuildModel().GetEntityTypes()
            .Where(e => typeof(IUserOwned).IsAssignableFrom(e.ClrType))
            .ToList();

        Assert.Contains(ownedTypes, e => e.ClrType == typeof(FinancialSource));
        Assert.Contains(ownedTypes, e => e.ClrType == typeof(Category));
        Assert.All(ownedTypes, e =>
        {
            Assert.NotNull(e.FindDeclaredQueryFilter(AppDbContext.UserIsolationFilter));
            Assert.True(e.FindProperty(nameof(IUserOwned.UserId))!.IsConcurrencyToken);
        });
    }

    [Fact]
    public void Category_UserIdOpcionalParaGlobaisETipoComoTexto()
    {
        var entity = Entity<Category>();

        Assert.Equal("Categories", entity.GetTableName());
        Assert.True(entity.FindProperty(nameof(Category.UserId))!.IsNullable);
        Assert.Equal(Category.NameMaxLength, entity.FindProperty(nameof(Category.Name))!.GetMaxLength());
        Assert.Equal(typeof(string), entity.FindProperty(nameof(Category.Kind))!.GetTypeMapping().Converter?.ProviderClrType);
        Assert.Null(entity.FindProperty(nameof(Category.IsGlobal)));
        Assert.Null(entity.FindProperty(nameof(Category.IsSubcategory)));
        Assert.Null(entity.FindProperty(nameof(Category.IsArchived)));
    }

    [Fact]
    public void Category_NomeUnicoPorDonoPrincipalETipo_IncluindoNulos()
    {
        var index = Assert.Single(Entity<Category>().GetIndexes(), i => i.IsUnique);

        Assert.Equal(
            [nameof(Category.UserId), nameof(Category.ParentId), nameof(Category.Kind), nameof(Category.Name)],
            index.Properties.Select(p => p.Name));
        // Sem filtro "IS NOT NULL": globais e categorias principais (ParentId nulo) também são verificadas.
        Assert.Null(index.GetFilter());
    }

    [Fact]
    public void Category_SubcategoriaApontaParaPrincipalSemCascade()
    {
        var parentKey = Assert.Single(
            Entity<Category>().GetForeignKeys(),
            fk => fk.PrincipalEntityType.ClrType == typeof(Category));

        Assert.Equal(nameof(Category.ParentId), Assert.Single(parentKey.Properties).Name);
        Assert.Equal(DeleteBehavior.Restrict, parentKey.DeleteBehavior);
    }
}
