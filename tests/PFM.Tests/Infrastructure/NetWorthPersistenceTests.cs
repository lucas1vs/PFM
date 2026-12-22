using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using PFM.API.ErrorHandling;
using PFM.Domain.Accounts;
using PFM.Domain.Categories;
using PFM.Domain.Common;
using PFM.Domain.NetWorth;
using PFM.Infrastructure.Persistence;

namespace PFM.Tests.Infrastructure;

/// <summary>Patrimônio registrado no SQL Server real: o que o banco e o SaveChanges recusam sozinhos, e a migration.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class NetWorthPersistenceTests(SqlServerFixture database)
{
    private const string PreviousMigration = "AddSavingsBoxes";

    private static readonly DateOnly May = new(2026, 5, 1);
    private static readonly DateOnly Today = new(2026, 6, 15);
    private static readonly DateTimeOffset Now = new(2026, 6, 15, 15, 0, 0, TimeSpan.Zero);
    private static readonly NetWorthTotals Totals = new(100m, 20m, 30m, 7m, 40m, 5m, 1m);
    private static readonly NetWorthTotals Changed = Totals with { GeneralMoney = 90m };

    private static NetWorthSnapshot Take(Guid userId) => NetWorthSnapshot.Take(userId, May, Totals, Today, Now);

    [Fact]
    public async Task MesRepetido_ENumeroDeCorrecaoRepetido_OBancoRecusa_EOHandlerResponde409()
    {
        var userId = await database.CreateUserAsync();
        var snapshot = await database.SaveAsync(userId, Take(userId));
        var month = await AssertRefusedAsync(userId, "IX_NetWorthSnapshots_UserId_Month", db => db.Add(Take(userId)));
        Assert.Equal(409, ExpectedExceptionHandler.Classify(month)?.Status);

        await database.SaveAsync(userId, snapshot.Correct(Totals, Changed, null, Now));
        var again = NetWorthCorrectionNumberedOne(snapshot);
        var number = await AssertRefusedAsync(userId, "IX_NetWorthCorrections_SnapshotId_Number", db => db.Add(again));
        Assert.Equal(409, ExpectedExceptionHandler.Classify(number)?.Status);

        // Outro usuário tem o próprio registro do mesmo mês.
        var other = await database.CreateUserAsync();
        await database.SaveAsync(other, Take(other));
    }

    /// <summary>Outra leitura do mesmo registro, que ainda não viu a primeira correção.</summary>
    private static NetWorthCorrection NetWorthCorrectionNumberedOne(NetWorthSnapshot snapshot)
    {
        typeof(NetWorthSnapshot).GetProperty(nameof(NetWorthSnapshot.CorrectionCount))!.SetValue(snapshot, 0);
        return snapshot.Correct(Totals, Changed, null, Now);
    }

    [Fact]
    public void IndicesUnicos_BatemComOTratamentoDeErro()
    {
        using var context = database.CreateContext(null);
        var indexes = new[] { typeof(NetWorthSnapshot), typeof(NetWorthCorrection) }
            .SelectMany(t => context.Model.FindEntityType(t)!.GetIndexes()).Where(i => i.IsUnique).Select(i => i.GetDatabaseName()!);
        Assert.Equal(ExpectedExceptionHandler.NetWorthIndexes.Order(), indexes.Order());
    }

    [Fact]
    public async Task ValoresQueNaoFecham_OBancoRecusa()
    {
        var userId = await database.CreateUserAsync();
        await AssertRefusedAsync(userId, "CK_NetWorthSnapshots_Totals",
            db => db.Add(Take(userId)).Property(s => s.NetWorth).CurrentValue = 999m);
        await AssertRefusedAsync(userId, "CK_NetWorthSnapshots_Totals",
            db => db.Add(Take(userId)).Property(s => s.TotalAssets).CurrentValue = 999m);
        await AssertRefusedAsync(userId, "CK_NetWorthSnapshots_Month",
            db => db.Add(Take(userId)).Property(s => s.Month).CurrentValue = new DateOnly(2026, 5, 2));

        var snapshot = await database.SaveAsync(userId, Take(userId));
        await AssertRefusedAsync(userId, "CK_NetWorthCorrections_Totals",
            db => db.Add(snapshot.Correct(Totals, Changed, null, Now)).Property(c => c.TotalLiabilities).CurrentValue = 0m);
    }

    [Fact]
    public async Task Historico_NaoMuda_NaoEApagado_ENaoTrocaDeDono()
    {
        var userId = await database.CreateUserAsync();
        var other = await database.CreateUserAsync();
        var snapshot = await database.SaveAsync(userId, Take(userId));
        await database.SaveAsync(userId, snapshot.Correct(Totals, Changed, null, Now));

        await AssertImmutableAsync<DomainException>(userId, async db => db.Entry(await db.NetWorthSnapshots.SingleAsync()).Property(s => s.NetWorth).CurrentValue = 1m);
        await AssertImmutableAsync<DomainException>(userId, async db => db.Entry(await db.NetWorthSnapshots.SingleAsync()).Property(s => s.Month).CurrentValue = May.AddMonths(-1));
        await AssertImmutableAsync<DomainException>(userId, async db => db.Remove(await db.NetWorthSnapshots.SingleAsync()));
        await AssertImmutableAsync<DomainException>(userId, async db => db.Entry(await db.NetWorthCorrections.SingleAsync()).Property(c => c.Reason).CurrentValue = "x");
        await AssertImmutableAsync<DomainException>(userId, async db => db.Remove(await db.NetWorthCorrections.SingleAsync()));

        // O dono do registro faz parte da chave das correções: o EF recusa a troca antes mesmo do SaveChanges.
        await using (var context = database.CreateContext(userId))
        {
            var entry = context.Entry(await context.NetWorthSnapshots.SingleAsync());
            Assert.Throws<InvalidOperationException>(() => entry.Property(s => s.UserId).CurrentValue = other);
        }

        await AssertImmutableAsync<OwnershipViolationException>(userId, async db => db.Entry(await db.NetWorthCorrections.SingleAsync()).Property(c => c.UserId).CurrentValue = other);
        await AssertImmutableAsync<OwnershipViolationException>(other, db =>
        {
            db.Add(Take(userId));
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task OutroUsuario_NaoVe_NemCorrigeRegistroAlheio()
    {
        var userId = await database.CreateUserAsync();
        var other = await database.CreateUserAsync();
        var snapshot = await database.SaveAsync(userId, Take(userId));
        await database.SaveAsync(userId, snapshot.Correct(Totals, Changed, null, Now));

        await using var context = database.CreateContext(other);
        Assert.False(await context.NetWorthSnapshots.AnyAsync() || await context.NetWorthCorrections.AnyAsync());

        // Correção com o dono certo, mas apontando para o registro de outro: a FK composta recusa.
        var own = Take(other);
        await AssertRefusedAsync(other, "FK_NetWorthCorrections_NetWorthSnapshots_UserId_SnapshotId",
            db =>
            {
                var entry = db.Add(own.Correct(Totals, Changed, null, Now));
                entry.Property(c => c.SnapshotId).CurrentValue = snapshot.Id;
                entry.Property(c => c.Number).CurrentValue = 2;
            });
    }

    [Fact]
    public async Task Migration_SobeEDesceSemRegistros_EComRegistroParaSemApagarNada()
    {
        var name = $"PFM_{Guid.NewGuid():N}";
        await using var admin = database.CreateContext(null, name);
        var migrator = admin.GetService<IMigrator>();
        try
        {
            await migrator.MigrateAsync("AddNetWorthSnapshots");
            await migrator.MigrateAsync(PreviousMigration);
            Assert.Equal(0, await TablesAsync(admin));
            await migrator.MigrateAsync("AddNetWorthSnapshots");
            Assert.Equal(2, await TablesAsync(admin));

            var userId = await database.CreateUserAsync(name);
            await using (var context = database.CreateContext(userId, name))
            {
                context.Add(Take(userId));
                await context.SaveChangesAsync();
            }

            var ex = await Assert.ThrowsAsync<SqlException>(() => migrator.MigrateAsync(PreviousMigration));
            Assert.Contains("Nada foi alterado", ex.Message, StringComparison.Ordinal);
            Assert.EndsWith("_AddNetWorthSnapshots", (await admin.Database.GetAppliedMigrationsAsync()).Last(), StringComparison.Ordinal);
            await using var after = database.CreateContext(userId, name);
            Assert.Equal(Totals, (await after.NetWorthSnapshots.SingleAsync()).Totals());
        }
        finally
        {
            await admin.Database.EnsureDeletedAsync();
        }
    }

    /// <summary>
    /// Deadlock de verdade: a gravação já travou a fonte e espera a leitura das categorias; a leitura vai atrás da fonte. O SQL
    /// Server desfaz a leitura, que recomeça e vê a gravação inteira, e quem gravava não percebe nada.
    /// </summary>
    [Fact]
    public async Task LeituraConsistente_EmDeadlock_RecomecaSozinha_ENaoDerrubaAGravacao()
    {
        var userId = await database.CreateUserAsync();
        await database.SaveAsync(userId, FinancialSource.Create(userId, "Banco", FinancialSourceType.BankAccount, Now));
        await using var writer = database.CreateContext(userId);
        await using var reader = database.CreateContext(userId);
        await using var transaction = await writer.Database.BeginTransactionAsync();
        (await writer.FinancialSources.SingleAsync()).Rename("Banco novo");
        await writer.SaveChangesAsync();

        var attempts = 0;
        var writing = Task.CompletedTask;
        var (names, categories) = await reader.ReadConsistentlyAsync(async token =>
        {
            attempts++;
            var before = await reader.Categories.CountAsync(c => c.UserId == userId, token);
            if (attempts == 1)
            {
                writer.Add(Category.Create(userId, "Comida", CategoryKind.Expense, Now));
                writing = Task.Run(async () =>
                {
                    await writer.SaveChangesAsync();
                    await transaction.CommitAsync();
                }, token);
                await Task.Delay(500, token); // a gravação chega à categoria e fica esperando
            }

            return (await reader.FinancialSources.AsNoTracking().Select(s => s.Name).ToListAsync(token), before);
        });
        await writing;

        Assert.Equal((2, "Banco novo", 1), (attempts, Assert.Single(names), categories));
    }

    /// <summary>A de dentro usa a transação da de fora; numa transação que não garante a consistência, recusa.</summary>
    [Fact]
    public async Task LeituraConsistente_DentroDeOutra_ParticipaDela_EDeTransacaoMaisFraca_Recusa()
    {
        await using var context = database.CreateContext(await database.CreateUserAsync());

        var (outer, inner) = await context.ReadConsistentlyAsync(async token =>
        {
            var transaction = context.Database.CurrentTransaction!.TransactionId;
            return (transaction, await context.ReadConsistentlyAsync(
                _ => Task.FromResult(context.Database.CurrentTransaction!.TransactionId), token));
        });
        Assert.Equal(outer, inner);
        Assert.Null(context.Database.CurrentTransaction);

        await using var weaker = await context.Database.BeginTransactionAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => context.ReadConsistentlyAsync(_ => Task.FromResult(0)));
    }

    // ---------- Apoio ----------

    private static Task<int> TablesAsync(AppDbContext admin) =>
        admin.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM sys.tables WHERE name LIKE 'NetWorth%'").SingleAsync();

    private async Task<DbUpdateException> AssertRefusedAsync(Guid userId, string constraint, Action<AppDbContext> change)
    {
        await using var context = database.CreateContext(userId);
        change(context);
        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
        Assert.Contains(constraint, ex.InnerException!.Message, StringComparison.Ordinal);
        return ex;
    }

    private async Task AssertImmutableAsync<TException>(Guid userId, Func<AppDbContext, Task> change)
        where TException : Exception
    {
        await using var context = database.CreateContext(userId);
        await change(context);
        await Assert.ThrowsAsync<TException>(() => context.SaveChangesAsync());
    }
}
