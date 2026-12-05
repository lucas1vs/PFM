using Microsoft.EntityFrameworkCore;
using PFM.Domain.Categories;
using PFM.Domain.Common;
using PFM.Infrastructure.Persistence;

namespace PFM.Tests.Infrastructure;

/// <summary>
/// Integridade da hierarquia de categorias com SQL Server real, inclusive contra alterações feitas
/// diretamente pelo ChangeTracker (fora dos métodos do domínio).
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class CategoryHierarchyIntegrityTests(SqlServerFixture db)
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

    private async Task<(Guid User, Category Root, Category Sub)> CreateRootWithSubAsync(CategoryKind kind = CategoryKind.Expense)
    {
        var user = await db.CreateUserAsync();
        var root = Category.Create(user, "Moradia", kind, Now);
        var sub = root.CreateSubcategory(user, "Aluguel", Now);
        await db.SaveAsync(user, root, sub);
        return (user, root, sub);
    }

    private async Task<Category> ReloadAsync(Guid user, Guid id)
    {
        await using var context = db.CreateContext(user);
        return await context.Categories.AsNoTracking().SingleAsync(c => c.Id == id);
    }

    // ---------------- Alterações diretas em categorias existentes ----------------

    [Fact]
    public async Task TrocarTipoDaSubcategoria_EhRecusado()
    {
        var (user, _, sub) = await CreateRootWithSubAsync();

        await using (var context = db.CreateContext(user))
        {
            var tracked = await context.Categories.SingleAsync(c => c.Id == sub.Id);
            context.Entry(tracked).Property(c => c.Kind).CurrentValue = CategoryKind.Income;

            await Assert.ThrowsAsync<DomainException>(() => context.SaveChangesAsync());
        }

        Assert.Equal(CategoryKind.Expense, (await ReloadAsync(user, sub.Id)).Kind);
    }

    [Fact]
    public async Task TrocarTipoDaPrincipalComSubcategorias_EhRecusado()
    {
        var (user, root, _) = await CreateRootWithSubAsync();

        await using (var context = db.CreateContext(user))
        {
            var tracked = await context.Categories.SingleAsync(c => c.Id == root.Id);
            context.Entry(tracked).Property(c => c.Kind).CurrentValue = CategoryKind.Income;

            await Assert.ThrowsAsync<DomainException>(() => context.SaveChangesAsync());
        }

        Assert.Equal(CategoryKind.Expense, (await ReloadAsync(user, root.Id)).Kind);
    }

    [Fact]
    public async Task TrocarTipoDaPrincipalESubcategoriasJuntas_TambemEhRecusado()
    {
        var (user, root, sub) = await CreateRootWithSubAsync();

        await using var context = db.CreateContext(user);
        foreach (var category in await context.Categories.Where(c => c.Id == root.Id || c.Id == sub.Id).ToListAsync())
        {
            context.Entry(category).Property(c => c.Kind).CurrentValue = CategoryKind.Income;
        }

        await Assert.ThrowsAsync<DomainException>(() => context.SaveChangesAsync());
    }

    [Fact]
    public async Task TransformarSubcategoriaEmPrincipal_EhRecusado()
    {
        var (user, root, sub) = await CreateRootWithSubAsync();

        await using (var context = db.CreateContext(user))
        {
            var tracked = await context.Categories.SingleAsync(c => c.Id == sub.Id);
            context.Entry(tracked).Property(c => c.ParentId).CurrentValue = null;

            await Assert.ThrowsAsync<DomainException>(() => context.SaveChangesAsync());
        }

        Assert.Equal(root.Id, (await ReloadAsync(user, sub.Id)).ParentId);
    }

    [Fact]
    public async Task PendurarPrincipalComFilhasEmOutraPrincipal_TerceiroNivel_EhRecusado()
    {
        var (user, root, _) = await CreateRootWithSubAsync();
        var otherRoot = await db.SaveAsync(user, Category.Create(user, "Lazer", CategoryKind.Expense, Now));

        await using (var context = db.CreateContext(user))
        {
            var tracked = await context.Categories.SingleAsync(c => c.Id == root.Id);
            context.Entry(tracked).Property(c => c.ParentId).CurrentValue = otherRoot.Id;

            await Assert.ThrowsAsync<DomainException>(() => context.SaveChangesAsync());
        }

        Assert.Null((await ReloadAsync(user, root.Id)).ParentId);
    }

    [Fact]
    public async Task MoverSubcategoriaParaOutraPrincipalPropria_EhRecusado()
    {
        var (user, _, sub) = await CreateRootWithSubAsync();
        var otherRoot = await db.SaveAsync(user, Category.Create(user, "Lazer", CategoryKind.Expense, Now));

        await using var context = db.CreateContext(user);
        var tracked = await context.Categories.SingleAsync(c => c.Id == sub.Id);
        context.Entry(tracked).Property(c => c.ParentId).CurrentValue = otherRoot.Id;

        await Assert.ThrowsAsync<DomainException>(() => context.SaveChangesAsync());
    }

    [Fact]
    public async Task AlteracaoDiretaNoSaveChangesSincrono_TambemEhRecusada()
    {
        var (user, _, sub) = await CreateRootWithSubAsync();

        await using var context = db.CreateContext(user);
        var tracked = await context.Categories.SingleAsync(c => c.Id == sub.Id);
        context.Entry(tracked).Property(c => c.Kind).CurrentValue = CategoryKind.Income;

        Assert.Throws<DomainException>(() => context.SaveChanges());
    }

    [Fact]
    public async Task RenomearEArquivarPeloDominio_ContinuaFuncionando()
    {
        var (user, root, sub) = await CreateRootWithSubAsync();

        await using (var context = db.CreateContext(user))
        {
            (await context.Categories.SingleAsync(c => c.Id == sub.Id)).Rename("Aluguel e condomínio");
            (await context.Categories.SingleAsync(c => c.Id == root.Id)).Archive(Now);
            await context.SaveChangesAsync();
        }

        Assert.Equal("Aluguel e condomínio", (await ReloadAsync(user, sub.Id)).Name);
        Assert.True((await ReloadAsync(user, root.Id)).IsArchived);
    }

    // ---------------- Criação com dados forjados ----------------

    [Fact]
    public async Task CriarSubcategoriaComTipoDiferenteDaPrincipal_EhRecusado()
    {
        var user = await db.CreateUserAsync();
        var root = await db.SaveAsync(user, Category.Create(user, "Moradia", CategoryKind.Expense, Now));

        await using var context = db.CreateContext(user);
        var sub = root.CreateSubcategory(user, "Reembolso", Now);
        context.Categories.Add(sub);
        context.Entry(sub).Property(c => c.Kind).CurrentValue = CategoryKind.Income;

        await Assert.ThrowsAsync<DomainException>(() => context.SaveChangesAsync());
    }

    [Fact]
    public async Task CriarPrincipalESubcategoriaNoMesmoSaveChangesComTiposDiferentes_EhRecusado()
    {
        var user = await db.CreateUserAsync();
        var root = Category.Create(user, "Moradia", CategoryKind.Expense, Now);
        var sub = root.CreateSubcategory(user, "Reembolso", Now);

        await using var context = db.CreateContext(user);
        context.Categories.AddRange(root, sub);
        context.Entry(sub).Property(c => c.Kind).CurrentValue = CategoryKind.Income;

        await Assert.ThrowsAsync<DomainException>(() => context.SaveChangesAsync());
    }

    [Fact]
    public async Task CriarTerceiroNivelApontandoParaSubcategoria_EhRecusado()
    {
        var (user, root, sub) = await CreateRootWithSubAsync();

        await using var context = db.CreateContext(user);
        var third = root.CreateSubcategory(user, "Reajuste", Now);
        context.Categories.Add(third);
        context.Entry(third).Property(c => c.ParentId).CurrentValue = sub.Id;

        await Assert.ThrowsAsync<DomainException>(() => context.SaveChangesAsync());
    }

    [Fact]
    public async Task CriarTerceiroNivelNoMesmoSaveChanges_EhRecusado()
    {
        var user = await db.CreateUserAsync();
        var root = Category.Create(user, "Moradia", CategoryKind.Expense, Now);
        var sub = root.CreateSubcategory(user, "Aluguel", Now);
        var third = root.CreateSubcategory(user, "Reajuste", Now);

        await using var context = db.CreateContext(user);
        context.Categories.AddRange(root, sub, third);
        context.Entry(third).Property(c => c.ParentId).CurrentValue = sub.Id;

        await Assert.ThrowsAsync<DomainException>(() => context.SaveChangesAsync());
    }

    [Fact]
    public async Task CriarSubcategoriaSobPrincipalArquivada_ForjandoParentId_EhRecusado()
    {
        var user = await db.CreateUserAsync();
        var archived = Category.Create(user, "Antiga", CategoryKind.Expense, Now);
        archived.Archive(Now);
        var active = Category.Create(user, "Atual", CategoryKind.Expense, Now);
        await db.SaveAsync(user, archived, active);

        await using var context = db.CreateContext(user);
        var sub = active.CreateSubcategory(user, "Infiltrada", Now);
        context.Categories.Add(sub);
        context.Entry(sub).Property(c => c.ParentId).CurrentValue = archived.Id;

        await Assert.ThrowsAsync<DomainException>(() => context.SaveChangesAsync());
    }

    [Fact]
    public async Task CriarSubcategoriaApontandoParaPrincipalInexistente_EhRecusado()
    {
        var user = await db.CreateUserAsync();
        var root = await db.SaveAsync(user, Category.Create(user, "Moradia", CategoryKind.Expense, Now));

        await using var context = db.CreateContext(user);
        var sub = root.CreateSubcategory(user, "Fantasma", Now);
        context.Categories.Add(sub);
        context.Entry(sub).Property(c => c.ParentId).CurrentValue = Guid.NewGuid();

        await Assert.ThrowsAsync<OwnershipViolationException>(() => context.SaveChangesAsync());
    }

    [Fact]
    public async Task CriarSubcategoriaSobGlobalDoMesmoTipo_ContinuaPermitido()
    {
        var user = await db.CreateUserAsync();
        var global = await db.CreateGlobalCategoryAsync($"Transporte {Guid.NewGuid():N}", CategoryKind.Expense);

        var sub = await db.SaveAsync(user, global.CreateSubcategory(user, "Metrô", Now));

        Assert.Equal(global.Id, (await ReloadAsync(user, sub.Id)).ParentId);
    }

    [Fact]
    public async Task CriarSubcategoriaSobGlobalComTipoForjado_EhRecusado()
    {
        var user = await db.CreateUserAsync();
        var global = await db.CreateGlobalCategoryAsync($"Transporte {Guid.NewGuid():N}", CategoryKind.Expense);

        await using var context = db.CreateContext(user);
        var sub = global.CreateSubcategory(user, "Reembolso", Now);
        context.Categories.Add(sub);
        context.Entry(sub).Property(c => c.Kind).CurrentValue = CategoryKind.Income;

        await Assert.ThrowsAsync<DomainException>(() => context.SaveChangesAsync());
    }
}
