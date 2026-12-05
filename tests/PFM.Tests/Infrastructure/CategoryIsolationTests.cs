using Microsoft.EntityFrameworkCore;
using PFM.Domain.Categories;

namespace PFM.Tests.Infrastructure;

/// <summary>
/// Leitura de categorias com SQL Server real: cada usuário vê as suas e as globais; nunca as de outro.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class CategoryIsolationTests(SqlServerFixture db)
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Usuario_VeSuasCategoriasEAsGlobais_MasNaoAsDeOutroUsuario()
    {
        var userA = await db.CreateUserAsync();
        var userB = await db.CreateUserAsync();
        var global = await db.CreateGlobalCategoryAsync($"Global {Guid.NewGuid():N}", CategoryKind.Expense);
        var ofA = await db.SaveAsync(userA, Category.Create(userA, "Moradia", CategoryKind.Expense, Now));
        var ofB = await db.SaveAsync(userB, Category.Create(userB, "Moradia", CategoryKind.Expense, Now));

        await using var contextA = db.CreateContext(userA);
        var visibleToA = await contextA.Categories.Select(c => c.Id).ToListAsync();

        Assert.Contains(ofA.Id, visibleToA);
        Assert.Contains(global.Id, visibleToA);
        Assert.DoesNotContain(ofB.Id, visibleToA);
        Assert.All(await contextA.Categories.ToListAsync(), c => Assert.True(c.UserId is null || c.UserId == userA));
    }

    [Fact]
    public async Task OutroUsuario_NaoBuscaCategoriaNemSubcategoriaDeAPorId()
    {
        var userA = await db.CreateUserAsync();
        var userB = await db.CreateUserAsync();
        var root = Category.Create(userA, "Lazer", CategoryKind.Expense, Now);
        var sub = root.CreateSubcategory(userA, "Cinema", Now);
        await db.SaveAsync(userA, root, sub);

        await using var contextB = db.CreateContext(userB);

        Assert.Null(await contextB.Categories.FindAsync(root.Id));
        Assert.Null(await contextB.Categories.FindAsync(sub.Id));
        Assert.False(await contextB.Categories.AnyAsync(c => c.UserId == userA));
        Assert.False(await contextB.Categories.AnyAsync(c => c.ParentId == root.Id));
    }

    [Fact]
    public async Task SubcategoriaDoUsuarioSobGlobal_NaoApareceParaOutroUsuario()
    {
        var userA = await db.CreateUserAsync();
        var userB = await db.CreateUserAsync();
        var global = await db.CreateGlobalCategoryAsync($"Alimentação {Guid.NewGuid():N}", CategoryKind.Expense);
        var subOfA = await db.SaveAsync(userA, global.CreateSubcategory(userA, "Delivery", Now));

        await using var contextB = db.CreateContext(userB);

        Assert.NotNull(await contextB.Categories.FindAsync(global.Id));
        Assert.Null(await contextB.Categories.FindAsync(subOfA.Id));
    }

    [Fact]
    public async Task SemUsuarioAutenticado_SoAsGlobaisAparecem()
    {
        var userA = await db.CreateUserAsync();
        var global = await db.CreateGlobalCategoryAsync($"Salário {Guid.NewGuid():N}", CategoryKind.Income);
        await db.SaveAsync(userA, Category.Create(userA, "Freelas", CategoryKind.Income, Now));

        await using var anonymous = db.CreateContext(currentUserId: null);
        var visible = await anonymous.Categories.ToListAsync();

        Assert.Contains(visible, c => c.Id == global.Id);
        Assert.All(visible, c => Assert.Null(c.UserId));
    }

    [Fact]
    public async Task NomeDuplicado_MesmoUsuarioMesmoNivelETipo_EhRecusadoPeloBanco_IgnorandoMaiusculas()
    {
        var userA = await db.CreateUserAsync();
        await db.SaveAsync(userA, Category.Create(userA, "Lazer", CategoryKind.Expense, Now));

        await Assert.ThrowsAsync<DbUpdateException>(() =>
            db.SaveAsync(userA, Category.Create(userA, "LAZER", CategoryKind.Expense, Now)));
    }

    [Fact]
    public async Task MesmoNome_EmTiposDiferentesOuPrincipaisDiferentes_EhPermitido()
    {
        var userA = await db.CreateUserAsync();
        var expense = Category.Create(userA, "Outros", CategoryKind.Expense, Now);
        var income = Category.Create(userA, "Outros", CategoryKind.Income, Now);
        var moradia = Category.Create(userA, "Moradia", CategoryKind.Expense, Now);

        await db.SaveAsync(userA, expense, income, moradia,
            expense.CreateSubcategory(userA, "Diversos", Now),
            moradia.CreateSubcategory(userA, "Diversos", Now));

        await using var contextA = db.CreateContext(userA);
        Assert.Equal(2, await contextA.Categories.CountAsync(c => c.UserId == userA && c.Name == "Diversos"));
    }

    [Fact]
    public async Task SubcategoriaDuplicada_NaMesmaPrincipal_EhRecusadaPeloBanco()
    {
        var userA = await db.CreateUserAsync();
        var root = await db.SaveAsync(userA, Category.Create(userA, "Moradia", CategoryKind.Expense, Now));
        await db.SaveAsync(userA, root.CreateSubcategory(userA, "Aluguel", Now));

        await Assert.ThrowsAsync<DbUpdateException>(() =>
            db.SaveAsync(userA, root.CreateSubcategory(userA, "aluguel", Now)));
    }
}
