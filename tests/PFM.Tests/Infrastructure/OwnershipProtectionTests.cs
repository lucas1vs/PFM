using Microsoft.EntityFrameworkCore;
using PFM.Domain.Accounts;
using PFM.Domain.Categories;
using PFM.Domain.Common;
using PFM.Infrastructure.Persistence;

namespace PFM.Tests.Infrastructure;

/// <summary>
/// Segurança das gravações (SaveChanges) com SQL Server real: criação, alteração e remoção
/// indevidas entre usuários, entidades desconectadas, dono forjado e categorias globais.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class OwnershipProtectionTests(SqlServerFixture db)
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

    private static FinancialSource Source(Guid owner, string name = "Nubank") =>
        FinancialSource.Create(owner, name, FinancialSourceType.BankAccount, Now);

    private async Task<FinancialSource> ReloadAsync(Guid owner, Guid id)
    {
        await using var context = db.CreateContext(owner);
        return await context.FinancialSources.AsNoTracking().SingleAsync(s => s.Id == id);
    }

    /// <summary>
    /// Simula um objeto montado pelo atacante (ex.: desserializado de um corpo de requisição):
    /// Id escolhido livremente, antes de o EF começar a rastreá-lo.
    /// </summary>
    private static T WithForcedId<T>(T entity, Guid id)
        where T : Entity
    {
        typeof(Entity).GetProperty(nameof(Entity.Id))!.SetValue(entity, id);
        return entity;
    }

    /// <summary>Monta "à mão" uma fonte com o Id da vítima, mas declarando o atacante como dono.</summary>
    private static FinancialSource ForgeWithId(AppDbContext context, Guid attacker, Guid victimEntityId)
    {
        var forged = WithForcedId(Source(attacker, "Hackeada"), victimEntityId);
        context.Attach(forged);
        return forged;
    }

    // ---------------- Criação ----------------

    [Fact]
    public async Task Criacao_ComUserIdDeOutroUsuario_EhRecusadaENadaEhGravado()
    {
        var userA = await db.CreateUserAsync();
        var userB = await db.CreateUserAsync();
        var plantedForA = Source(userA, "Plantada por B");

        await using (var contextB = db.CreateContext(userB))
        {
            contextB.FinancialSources.Add(plantedForA);
            await Assert.ThrowsAsync<OwnershipViolationException>(() => contextB.SaveChangesAsync());
        }

        await using var contextA = db.CreateContext(userA);
        Assert.False(await contextA.FinancialSources.AnyAsync(s => s.Id == plantedForA.Id));
    }

    [Fact]
    public async Task Criacao_SemUsuarioAutenticado_EhRecusada()
    {
        var userA = await db.CreateUserAsync();

        await using var anonymous = db.CreateContext(currentUserId: null);
        anonymous.FinancialSources.Add(Source(userA));

        await Assert.ThrowsAsync<OwnershipViolationException>(() => anonymous.SaveChangesAsync());
    }

    [Fact]
    public async Task Criacao_SincronaTambemEhProtegida()
    {
        var userA = await db.CreateUserAsync();
        var userB = await db.CreateUserAsync();

        await using var contextB = db.CreateContext(userB);
        contextB.FinancialSources.Add(Source(userA));

        Assert.Throws<OwnershipViolationException>(() => contextB.SaveChanges());
    }

    [Fact]
    public async Task Criacao_DeCategoriaGlobalPorUsuario_EhRecusada()
    {
        var userA = await db.CreateUserAsync();

        await using var contextA = db.CreateContext(userA);
        contextA.Categories.Add(Category.CreateGlobal($"Global {Guid.NewGuid():N}", CategoryKind.Expense, Now));

        await Assert.ThrowsAsync<OwnershipViolationException>(() => contextA.SaveChangesAsync());
    }

    [Fact]
    public async Task Criacao_DeSubcategoriaSobCategoriaDeOutroUsuario_EhRecusada()
    {
        var userA = await db.CreateUserAsync();
        var userB = await db.CreateUserAsync();
        var rootOfB = await db.SaveAsync(userB, Category.Create(userB, "Moradia", CategoryKind.Expense, Now));
        var rootOfA = Category.Create(userA, "Lazer", CategoryKind.Expense, Now);
        await db.SaveAsync(userA, rootOfA);

        await using var contextA = db.CreateContext(userA);
        var sub = rootOfA.CreateSubcategory(userA, "Infiltrada", Now);
        contextA.Categories.Add(sub);
        // Ataque: troca a principal para a categoria de B, por fora do domínio.
        contextA.Entry(sub).Property(c => c.ParentId).CurrentValue = rootOfB.Id;

        await Assert.ThrowsAsync<OwnershipViolationException>(() => contextA.SaveChangesAsync());
    }

    [Fact]
    public async Task Criacao_DeSubcategoriaSobGlobal_EhPermitidaEAGlobalNaoMuda()
    {
        var userA = await db.CreateUserAsync();
        var global = await db.CreateGlobalCategoryAsync($"Transporte {Guid.NewGuid():N}", CategoryKind.Expense);

        var sub = await db.SaveAsync(userA, global.CreateSubcategory(userA, "Uber", Now));

        await using var contextA = db.CreateContext(userA);
        var reloadedGlobal = await contextA.Categories.AsNoTracking().SingleAsync(c => c.Id == global.Id);
        Assert.Null(reloadedGlobal.UserId);
        Assert.Equal(global.Name, reloadedGlobal.Name);
        Assert.Equal(global.Id, (await contextA.Categories.SingleAsync(c => c.Id == sub.Id)).ParentId);
    }

    [Fact]
    public async Task Criacao_DePrincipalESubcategoriaNoMesmoSaveChanges_EhPermitida()
    {
        var userA = await db.CreateUserAsync();
        var root = Category.Create(userA, "Educação", CategoryKind.Expense, Now);

        await db.SaveAsync(userA, root, root.CreateSubcategory(userA, "Cursos", Now));

        await using var contextA = db.CreateContext(userA);
        Assert.Equal(1, await contextA.Categories.CountAsync(c => c.ParentId == root.Id));
    }

    // ---------------- Alteração ----------------

    [Fact]
    public async Task Alteracao_DeEntidadeDesconectadaDeOutroUsuario_EhRecusada()
    {
        var userA = await db.CreateUserAsync();
        var userB = await db.CreateUserAsync();
        var sourceOfA = await db.SaveAsync(userA, Source(userA));
        var detached = await ReloadAsync(userA, sourceOfA.Id); // objeto "vazado" de A

        await using (var contextB = db.CreateContext(userB))
        {
            detached.Rename("Hackeada");
            contextB.FinancialSources.Update(detached);
            await Assert.ThrowsAsync<OwnershipViolationException>(() => contextB.SaveChangesAsync());
        }

        Assert.Equal("Nubank", (await ReloadAsync(userA, sourceOfA.Id)).Name);
    }

    [Fact]
    public async Task Alteracao_ComDonoForjado_EhBarradaPeloBanco()
    {
        var userA = await db.CreateUserAsync();
        var userB = await db.CreateUserAsync();
        var sourceOfA = await db.SaveAsync(userA, Source(userA));

        await using (var contextB = db.CreateContext(userB))
        {
            // B monta um objeto com o Id da fonte de A e se declara dono.
            // A checagem em memória passa, mas o UPDATE leva "WHERE UserId = B" e não acha a linha.
            var forged = ForgeWithId(contextB, userB, sourceOfA.Id);
            contextB.Entry(forged).Property(s => s.Name).IsModified = true;

            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => contextB.SaveChangesAsync());
        }

        Assert.Equal("Nubank", (await ReloadAsync(userA, sourceOfA.Id)).Name);
    }

    [Fact]
    public async Task Alteracao_TransferindoODonoParaOutroUsuario_EhRecusada()
    {
        var userA = await db.CreateUserAsync();
        var userB = await db.CreateUserAsync();
        var sourceOfA = await db.SaveAsync(userA, Source(userA));

        await using (var contextA = db.CreateContext(userA))
        {
            var tracked = await contextA.FinancialSources.SingleAsync(s => s.Id == sourceOfA.Id);

            // Desde os lançamentos, (UserId, Id) é chave alternativa da fonte (alvo da FK composta): o próprio EF
            // recusa mudar o dono já na atribuição, antes mesmo da proteção do SaveChanges.
            Assert.Throws<InvalidOperationException>(() => contextA.Entry(tracked).Property(s => s.UserId).CurrentValue = userB);
            await Assert.ThrowsAsync<InvalidOperationException>(() => contextA.SaveChangesAsync());
        }

        Assert.Equal(userA, (await ReloadAsync(userA, sourceOfA.Id)).UserId);
    }

    [Fact]
    public async Task Alteracao_PeloDono_FuncionaNormalmente()
    {
        var userA = await db.CreateUserAsync();
        var sourceOfA = await db.SaveAsync(userA, Source(userA));

        await using (var contextA = db.CreateContext(userA))
        {
            var tracked = await contextA.FinancialSources.SingleAsync(s => s.Id == sourceOfA.Id);
            tracked.Rename("Nubank PF");
            tracked.Archive(Now);
            await contextA.SaveChangesAsync();
        }

        var reloaded = await ReloadAsync(userA, sourceOfA.Id);
        Assert.Equal("Nubank PF", reloaded.Name);
        Assert.True(reloaded.IsArchived);
    }

    [Fact]
    public async Task Alteracao_DeCategoriaGlobalPorUsuario_EhRecusada()
    {
        var userA = await db.CreateUserAsync();
        var global = await db.CreateGlobalCategoryAsync($"Saúde {Guid.NewGuid():N}", CategoryKind.Expense);

        await using (var contextA = db.CreateContext(userA))
        {
            var tracked = await contextA.Categories.SingleAsync(c => c.Id == global.Id);
            // O domínio já impede Rename/Archive; aqui o ataque vai direto na propriedade.
            contextA.Entry(tracked).Property(c => c.Name).CurrentValue = "Hackeada";

            await Assert.ThrowsAsync<OwnershipViolationException>(() => contextA.SaveChangesAsync());
        }

        await using var check = db.CreateContext(userA);
        Assert.Equal(global.Name, (await check.Categories.AsNoTracking().SingleAsync(c => c.Id == global.Id)).Name);
    }

    [Fact]
    public async Task Alteracao_ApropriandoSeDeCategoriaGlobal_EhBarradaPeloBanco()
    {
        var userA = await db.CreateUserAsync();
        var global = await db.CreateGlobalCategoryAsync($"Impostos {Guid.NewGuid():N}", CategoryKind.Expense);

        await using (var contextA = db.CreateContext(userA))
        {
            // A monta uma categoria própria com o Id da global (dono forjado = A).
            var forged = WithForcedId(Category.Create(userA, "Minha agora", CategoryKind.Expense, Now), global.Id);
            contextA.Attach(forged);
            contextA.Entry(forged).Property(c => c.Name).IsModified = true;

            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => contextA.SaveChangesAsync());
        }

        await using var anonymous = db.CreateContext(currentUserId: null);
        var reloaded = await anonymous.Categories.AsNoTracking().SingleAsync(c => c.Id == global.Id);
        Assert.Null(reloaded.UserId);
        Assert.Equal(global.Name, reloaded.Name);
    }

    [Fact]
    public async Task Alteracao_MovendoSubcategoriaParaPrincipalDeOutroUsuario_EhRecusada()
    {
        var userA = await db.CreateUserAsync();
        var userB = await db.CreateUserAsync();
        var rootOfB = await db.SaveAsync(userB, Category.Create(userB, "Moradia", CategoryKind.Expense, Now));
        var rootOfA = Category.Create(userA, "Lazer", CategoryKind.Expense, Now);
        var subOfA = rootOfA.CreateSubcategory(userA, "Cinema", Now);
        await db.SaveAsync(userA, rootOfA, subOfA);

        await using var contextA = db.CreateContext(userA);
        var tracked = await contextA.Categories.SingleAsync(c => c.Id == subOfA.Id);
        contextA.Entry(tracked).Property(c => c.ParentId).CurrentValue = rootOfB.Id;

        // A categoria principal é imutável: a troca é recusada antes mesmo de checar a dona.
        await Assert.ThrowsAsync<DomainException>(() => contextA.SaveChangesAsync());
    }

    // ---------------- Remoção ----------------

    [Fact]
    public async Task Remocao_DeEntidadeDeOutroUsuario_EhRecusada()
    {
        var userA = await db.CreateUserAsync();
        var userB = await db.CreateUserAsync();
        var sourceOfA = await db.SaveAsync(userA, Source(userA));
        var detached = await ReloadAsync(userA, sourceOfA.Id);

        await using (var contextB = db.CreateContext(userB))
        {
            contextB.FinancialSources.Remove(detached);
            await Assert.ThrowsAsync<OwnershipViolationException>(() => contextB.SaveChangesAsync());
        }

        Assert.NotNull(await ReloadAsync(userA, sourceOfA.Id));
    }

    [Fact]
    public async Task Remocao_ComDonoForjado_EhBarradaPeloBanco()
    {
        var userA = await db.CreateUserAsync();
        var userB = await db.CreateUserAsync();
        var sourceOfA = await db.SaveAsync(userA, Source(userA));

        await using (var contextB = db.CreateContext(userB))
        {
            var forged = ForgeWithId(contextB, userB, sourceOfA.Id);
            contextB.Remove(forged);

            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => contextB.SaveChangesAsync());
        }

        Assert.NotNull(await ReloadAsync(userA, sourceOfA.Id));
    }

    [Fact]
    public async Task Remocao_DeCategoriaGlobalPorUsuario_EhRecusada()
    {
        var userA = await db.CreateUserAsync();
        var global = await db.CreateGlobalCategoryAsync($"Pets {Guid.NewGuid():N}", CategoryKind.Expense);

        await using (var contextA = db.CreateContext(userA))
        {
            contextA.Categories.Remove(await contextA.Categories.SingleAsync(c => c.Id == global.Id));
            await Assert.ThrowsAsync<OwnershipViolationException>(() => contextA.SaveChangesAsync());
        }

        await using var check = db.CreateContext(userA);
        Assert.True(await check.Categories.AnyAsync(c => c.Id == global.Id));
    }

    // ---------------- Operações de sistema ----------------

    [Fact]
    public async Task OperacaoDeSistema_PermiteCriarGlobalEVisivelParaTodos()
    {
        var userA = await db.CreateUserAsync();
        var userB = await db.CreateUserAsync();

        var global = await db.CreateGlobalCategoryAsync($"Educação {Guid.NewGuid():N}", CategoryKind.Expense);

        await using var contextA = db.CreateContext(userA);
        await using var contextB = db.CreateContext(userB);
        Assert.NotNull(await contextA.Categories.FindAsync(global.Id));
        Assert.NotNull(await contextB.Categories.FindAsync(global.Id));
    }

    [Fact]
    public async Task OperacaoDeSistema_AoTerminar_VoltaABloquearGravacoesSemUsuario()
    {
        var userA = await db.CreateUserAsync();

        await using var context = db.CreateContext(currentUserId: null);
        using (context.BeginSystemOperation())
        {
            context.Categories.Add(Category.CreateGlobal($"Global {Guid.NewGuid():N}", CategoryKind.Income, Now));
            await context.SaveChangesAsync();
        }

        context.FinancialSources.Add(Source(userA));
        await Assert.ThrowsAsync<OwnershipViolationException>(() => context.SaveChangesAsync());
    }

    [Fact]
    public async Task OperacaoDeSistema_NaoPodeSerAninhada()
    {
        await using var context = db.CreateContext(currentUserId: null);
        using var scope = context.BeginSystemOperation();

        Assert.Throws<InvalidOperationException>(() => context.BeginSystemOperation());
    }
}
