using System.Text;
using Microsoft.EntityFrameworkCore;
using PFM.Domain.Categories;
using PFM.Domain.Common;
using PFM.Infrastructure.Persistence;
using PFM.Infrastructure.Persistence.Seed;

namespace PFM.Tests.Infrastructure;

/// <summary>
/// Categorias globais iniciais criadas pela migration SeedGlobalCategories (HasData, Ids fixos).
/// Os bancos do fixture são criados aplicando as migrations, então isto testa a própria migration.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class GlobalCategorySeedTests(SqlServerFixture db)
{
    private static readonly (Guid Id, string Name, CategoryKind Kind)[] Expected =
    [
        (new Guid("bb6d3222-97ba-400a-928c-acbe621c3882"), "Alimentação", CategoryKind.Expense),
        (new Guid("d0db2c42-7d48-4856-8134-1cdddd098fee"), "Moradia", CategoryKind.Expense),
        (new Guid("ef2b3eb7-0f77-40e5-832d-c222632d200b"), "Transporte", CategoryKind.Expense),
        (new Guid("7f0650e0-706e-46b2-8629-5d18866f7ad1"), "Saúde", CategoryKind.Expense),
        (new Guid("94ebae1f-687d-40c0-bf01-275786923448"), "Lazer", CategoryKind.Expense),
        (new Guid("f0b08fb1-b3ba-4065-b532-befb0c2ccfb4"), "Educação", CategoryKind.Expense),
        (new Guid("73438c82-767f-4c0f-aabe-70de8ef95fd8"), "Salário", CategoryKind.Income),
        (new Guid("c0edcc2a-0998-4762-a243-4fb14b6eb08e"), "Renda extra", CategoryKind.Income),
    ];

    private static readonly Guid[] SeedIds = Expected.Select(e => e.Id).ToArray();

    [Fact]
    public void Seed_TemExatamenteAs8CategoriasCombinadas()
    {
        Assert.Equal(8, GlobalCategorySeed.Categories.Count);
        Assert.Equal(6, GlobalCategorySeed.Categories.Count(c => c.Kind == CategoryKind.Expense));
        Assert.Equal(2, GlobalCategorySeed.Categories.Count(c => c.Kind == CategoryKind.Income));
        Assert.Equal(
            Expected.OrderBy(e => e.Id),
            GlobalCategorySeed.Categories.Select(c => (c.Id, c.Name, c.Kind)).OrderBy(e => e.Id));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(SqlServerFixture.CaseSensitiveDatabase)]
    public async Task Migration_CriaAsGlobaisComIdsNomesETiposFixos(string? database)
    {
        await using var context = db.CreateContext(currentUserId: null, database);

        var seeded = await context.Categories.AsNoTracking()
            .Where(c => SeedIds.Contains(c.Id))
            .ToListAsync();

        Assert.Equal(8, seeded.Count);
        foreach (var (id, name, kind) in Expected)
        {
            var category = Assert.Single(seeded, c => c.Id == id);
            Assert.Equal(name, category.Name);
            Assert.Equal(kind, category.Kind);
            Assert.True(category.IsGlobal);
            Assert.Null(category.ParentId);
            Assert.False(category.IsArchived);
            Assert.Equal(GlobalCategorySeed.CreatedAt, category.CreatedAt);
            Assert.True(category.Name.IsNormalized(NormalizationForm.FormC));
        }
    }

    [Fact]
    public async Task TodoUsuario_EnxergaAsGlobais()
    {
        var userA = await db.CreateUserAsync();
        var userB = await db.CreateUserAsync();

        foreach (var user in new Guid?[] { userA, userB, null })
        {
            await using var context = db.CreateContext(user);
            var visible = await context.Categories.Select(c => c.Id).ToListAsync();
            Assert.All(SeedIds, id => Assert.Contains(id, visible));
        }
    }

    [Fact]
    public async Task Usuario_NaoConsegueRenomearNemArquivarPeloDominio()
    {
        var user = await db.CreateUserAsync();
        await using var context = db.CreateContext(user);
        var food = await context.Categories.SingleAsync(c => c.Id == Expected[0].Id);

        Assert.Throws<DomainException>(() => food.Rename("Comida"));
        Assert.Throws<DomainException>(() => food.Archive(DateTimeOffset.UtcNow));
    }

    [Fact]
    public async Task Usuario_NaoConsegueAlterarNemExcluirDiretoNoContexto()
    {
        var user = await db.CreateUserAsync();

        await using (var context = db.CreateContext(user))
        {
            // Ataque direto na propriedade, sem passar pelo domínio.
            var salary = await context.Categories.SingleAsync(c => c.Id == Expected[6].Id);
            context.Entry(salary).Property(c => c.Name).CurrentValue = "Hackeada";
            await Assert.ThrowsAsync<OwnershipViolationException>(() => context.SaveChangesAsync());
        }

        await using (var context = db.CreateContext(user))
        {
            var leisure = await context.Categories.SingleAsync(c => c.Id == Expected[4].Id);
            context.Categories.Remove(leisure);
            await Assert.ThrowsAsync<OwnershipViolationException>(() => context.SaveChangesAsync());
        }

        await using var check = db.CreateContext(currentUserId: null);
        var all = await check.Categories.AsNoTracking().Where(c => SeedIds.Contains(c.Id)).ToListAsync();
        Assert.Equal(8, all.Count);
        Assert.Equal("Salário", all.Single(c => c.Id == Expected[6].Id).Name);
    }

    [Fact]
    public async Task Usuario_PodeCriarSubcategoriaSobUmaGlobal()
    {
        var user = await db.CreateUserAsync();
        await using var context = db.CreateContext(user);
        var housing = await context.Categories.SingleAsync(c => c.Id == Expected[1].Id);

        var rent = housing.CreateSubcategory(user, $"Aluguel {Guid.NewGuid():N}", DateTimeOffset.UtcNow);
        context.Categories.Add(rent);
        await context.SaveChangesAsync();

        Assert.Equal(CategoryKind.Expense, rent.Kind);
        Assert.Equal(housing.Id, rent.ParentId);
    }
}
