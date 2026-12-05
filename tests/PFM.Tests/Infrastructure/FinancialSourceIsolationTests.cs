using Microsoft.EntityFrameworkCore;
using PFM.Domain.Accounts;

namespace PFM.Tests.Infrastructure;

/// <summary>
/// Segurança (BOLA/IDOR): com o SQL Server real, um usuário nunca enxerga nem altera fontes de outro.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class FinancialSourceIsolationTests(SqlServerFixture db)
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

    private async Task<FinancialSource> CreateSourceAsync(Guid owner, string name = "Nubank")
    {
        await using var context = db.CreateContext(owner);
        var source = FinancialSource.Create(owner, name, FinancialSourceType.BankAccount, Now);
        context.FinancialSources.Add(source);
        await context.SaveChangesAsync();
        return source;
    }

    [Fact]
    public async Task Dono_EnxergaSuaFonte()
    {
        var userA = await db.CreateUserAsync();
        var source = await CreateSourceAsync(userA);

        await using var context = db.CreateContext(userA);
        var loaded = await context.FinancialSources.SingleAsync(s => s.Id == source.Id);

        Assert.Equal("Nubank", loaded.Name);
        Assert.Equal(FinancialSourceType.BankAccount, loaded.Type);
    }

    [Fact]
    public async Task OutroUsuario_NaoListaNemBuscaPorIdAFonteDeA()
    {
        var userA = await db.CreateUserAsync();
        var userB = await db.CreateUserAsync();
        var source = await CreateSourceAsync(userA);

        await using var contextB = db.CreateContext(userB);

        Assert.Empty(await contextB.FinancialSources.ToListAsync());
        Assert.Null(await contextB.FinancialSources.FindAsync(source.Id));
        Assert.Null(await contextB.FinancialSources.FirstOrDefaultAsync(s => s.Id == source.Id));
        Assert.False(await contextB.FinancialSources.AnyAsync(s => s.UserId == userA));
    }

    [Fact]
    public async Task OutroUsuario_NaoConsegueAlterarFonteDeAViaExecuteUpdate()
    {
        var userA = await db.CreateUserAsync();
        var userB = await db.CreateUserAsync();
        var source = await CreateSourceAsync(userA);

        await using (var contextB = db.CreateContext(userB))
        {
            var affected = await contextB.FinancialSources
                .Where(s => s.Id == source.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(s => s.Name, "Hackeada"));

            Assert.Equal(0, affected);
        }

        await using var contextA = db.CreateContext(userA);
        Assert.Equal("Nubank", (await contextA.FinancialSources.SingleAsync(s => s.Id == source.Id)).Name);
    }

    [Fact]
    public async Task OutroUsuario_NaoConsegueArquivarFonteDeA()
    {
        var userA = await db.CreateUserAsync();
        var userB = await db.CreateUserAsync();
        var source = await CreateSourceAsync(userA);

        await using (var contextB = db.CreateContext(userB))
        {
            var target = await contextB.FinancialSources.FindAsync(source.Id);
            Assert.Null(target); // nada para arquivar: a fonte de A não existe para B

            var affected = await contextB.FinancialSources
                .Where(s => s.Id == source.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(s => s.ArchivedAt, Now));
            Assert.Equal(0, affected);
        }

        await using var contextA = db.CreateContext(userA);
        Assert.False((await contextA.FinancialSources.SingleAsync(s => s.Id == source.Id)).IsArchived);
    }

    [Fact]
    public async Task OutroUsuario_NaoConsegueApagarFonteDeAViaExecuteDelete()
    {
        var userA = await db.CreateUserAsync();
        var userB = await db.CreateUserAsync();
        var source = await CreateSourceAsync(userA);

        await using (var contextB = db.CreateContext(userB))
        {
            Assert.Equal(0, await contextB.FinancialSources.Where(s => s.Id == source.Id).ExecuteDeleteAsync());
        }

        await using var contextA = db.CreateContext(userA);
        Assert.True(await contextA.FinancialSources.AnyAsync(s => s.Id == source.Id));
    }

    [Fact]
    public async Task SemUsuarioAutenticado_NenhumaFonteEhRetornada()
    {
        var userA = await db.CreateUserAsync();
        await CreateSourceAsync(userA);

        await using var anonymous = db.CreateContext(currentUserId: null);

        Assert.Empty(await anonymous.FinancialSources.ToListAsync());
    }

    [Fact]
    public async Task Dono_ArquivaEReativaEPersiste()
    {
        var userA = await db.CreateUserAsync();
        var source = await CreateSourceAsync(userA);

        await using (var context = db.CreateContext(userA))
        {
            (await context.FinancialSources.SingleAsync(s => s.Id == source.Id)).Archive(Now);
            await context.SaveChangesAsync();
        }

        await using (var context = db.CreateContext(userA))
        {
            var archived = await context.FinancialSources.SingleAsync(s => s.Id == source.Id);
            Assert.True(archived.IsArchived);
            archived.Unarchive();
            await context.SaveChangesAsync();
        }

        await using var check = db.CreateContext(userA);
        Assert.False((await check.FinancialSources.SingleAsync(s => s.Id == source.Id)).IsArchived);
    }

    [Fact]
    public async Task MesmoUsuario_NaoPodeTerDuasFontesComMesmoNome_IgnorandoMaiusculas()
    {
        var userA = await db.CreateUserAsync();
        await CreateSourceAsync(userA, "Nubank");

        await Assert.ThrowsAsync<DbUpdateException>(() => CreateSourceAsync(userA, "NUBANK"));
    }

    [Fact]
    public async Task UsuariosDiferentes_PodemUsarOMesmoNome()
    {
        var userA = await db.CreateUserAsync();
        var userB = await db.CreateUserAsync();

        await CreateSourceAsync(userA, "Carteira");
        await CreateSourceAsync(userB, "Carteira");

        await using var contextB = db.CreateContext(userB);
        Assert.Single(await contextB.FinancialSources.ToListAsync());
    }
}
