using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using PFM.API.ErrorHandling;
using PFM.Domain.Accounts;
using PFM.Domain.Categories;
using PFM.Domain.Common;
using PFM.Domain.Recurrences;
using PFM.Domain.SavingsBoxes;
using PFM.Domain.Transactions;
using PFM.Infrastructure.Persistence;

namespace PFM.Tests.Infrastructure;

/// <summary>Caixinhas no SQL Server real: o que o banco e o SaveChanges recusam sozinhos, e a migration sobre dados antigos.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class SavingsBoxPersistenceTests(SqlServerFixture database)
{
    private static readonly DateOnly Today = new(2026, 6, 15);
    private static readonly DateTimeOffset Now = new(2026, 6, 15, 15, 0, 0, TimeSpan.Zero);

    private async Task<(Guid UserId, FinancialSource Bank, SavingsBox Box, FinancialSource Account)> SetupAsync()
    {
        var userId = await database.CreateUserAsync();
        var bank = FinancialSource.Create(userId, "Banco", FinancialSourceType.BankAccount, Now);
        var (box, account) = SavingsBox.Create(userId, "Reserva", null, 100m, null, bank, Today, Now);
        await database.SaveAsync(userId, bank, box, account);
        return (userId, bank, box, account);
    }

    [Fact]
    public async Task FksCompostas_RecusamVinculoComDadosDeOutroUsuario()
    {
        var alice = await SetupAsync();
        var bob = await SetupAsync();

        var (linked, linkedAccount) = SavingsBox.Create(bob.UserId, "X", null, null, null, bob.Bank, Today, Now);
        Force(linked, nameof(SavingsBox.LinkedSourceId), alice.Bank.Id);
        await AssertRefusedAsync(bob.UserId, "FK_SavingsBoxes_FinancialSources_UserId_LinkedSourceId", linked, linkedAccount);

        var opening = await database.SaveAsync(alice.UserId, Transaction.CreateAdjustment(alice.UserId, alice.Bank, 1m, Today, null, false, Today, Now));
        var (opened, openedAccount) = SavingsBox.Create(bob.UserId, "X", null, null, null, null, Today, Now);
        opened.RegisterOpening(opening);
        await AssertRefusedAsync(bob.UserId, "FK_SavingsBoxes_Transactions_UserId_OpeningTransactionId", opened, openedAccount);

        var recurrence = Recurrence.CreateDeposit(new SavingsBoxStatement(bob.Box, bob.Account, []), bob.Bank, 1m, null,
            RecurrenceFrequency.Monthly, Today, null, Today, Now);
        Force(recurrence, nameof(Recurrence.SavingsBoxId), alice.Box.Id);
        await AssertRefusedAsync(bob.UserId, "FK_Recurrences_SavingsBoxes_UserId_SavingsBoxId", recurrence);
    }

    [Fact]
    public async Task CheckConstraints_RecusamValoresInvalidos()
    {
        var s = await SetupAsync();

        var (box, account) = SavingsBox.Create(s.UserId, "X", null, 10m, null, null, Today, Now);
        Force(box, nameof(SavingsBox.TargetAmount), 0m);
        await AssertRefusedAsync(s.UserId, "CK_SavingsBoxes_TargetAmount", box, account);

        var statement = new SavingsBoxStatement(s.Box, s.Account, []);
        var withoutBox = Recurrence.CreateDeposit(statement, s.Bank, 1m, null, RecurrenceFrequency.Monthly, Today, null, Today, Now);
        Force<Guid?>(withoutBox, nameof(Recurrence.SavingsBoxId), null);
        await AssertRefusedAsync(s.UserId, "CK_Recurrences_Target", withoutBox);
    }

    [Fact]
    public async Task CaixinhaEFonte_SoSaoGravadasJuntas()
    {
        var s = await SetupAsync();
        var (box, account) = SavingsBox.Create(s.UserId, "X", null, null, null, null, Today, Now);

        await Assert.ThrowsAsync<DomainException>(() => database.SaveAsync(s.UserId, account));
        await Assert.ThrowsAsync<DomainException>(() => database.SaveAsync(s.UserId, box));
    }

    [Fact]
    public async Task VinculoTipoEAbertura_NaoMudam_ENadaEApagado()
    {
        var s = await SetupAsync();

        await AssertImmutableAsync(s.UserId, async db => db.Entry(await db.SavingsBoxes.SingleAsync()).Property(b => b.LinkedSourceId).CurrentValue = null);
        await AssertImmutableAsync(s.UserId, async db => db.Entry(await db.SavingsBoxes.SingleAsync()).Property(b => b.OpeningTransactionId).CurrentValue = Guid.NewGuid());
        await AssertImmutableAsync(s.UserId, async db => db.Remove(await db.SavingsBoxes.SingleAsync()));
        await AssertImmutableAsync(s.UserId, async db => db.Entry(await db.FinancialSources.SingleAsync(x => x.Id == s.Box.Id)).Property(x => x.Type).CurrentValue = FinancialSourceType.Cash);

        var closure = await database.SaveAsync(s.UserId, new SavingsBoxStatement(s.Box, s.Account, []).Close(false, Now));
        await AssertImmutableAsync(s.UserId, async db => db.Remove(await db.SavingsBoxClosures.SingleAsync(c => c.Id == closure.Id)));
        await AssertImmutableAsync(s.UserId, async db => db.Entry(await db.SavingsBoxClosures.SingleAsync()).Property(c => c.CreatedAt).CurrentValue = Now.AddDays(1));

        await using var other = database.CreateContext(await database.CreateUserAsync());
        Assert.False(await other.SavingsBoxClosures.AnyAsync());
        Assert.False(await other.SavingsBoxes.AnyAsync());
    }

    [Fact]
    public async Task Migration_PreservaAsRecorrenciasExistentes_EVoltaAtras()
    {
        var name = $"PFM_{Guid.NewGuid():N}";
        await using var admin = database.CreateContext(null, name);
        var migrator = admin.GetService<IMigrator>();
        try
        {
            await migrator.MigrateAsync("AddInstallmentPlansAndBudgets");
            var userId = await database.CreateUserAsync(name);
            var bank = FinancialSource.Create(userId, "Banco", FinancialSourceType.BankAccount, Now);
            var food = Category.Create(userId, "Comida", CategoryKind.Expense, Now);
            await using (var context = database.CreateContext(userId, name))
            {
                context.AddRange(bank, food);
                await context.SaveChangesAsync();
            }

            var id = Guid.NewGuid();
            await admin.Database.ExecuteSqlAsync($"""
                INSERT INTO Recurrences (Id, UserId, Type, Amount, SourceId, CategoryId, Frequency, StartDate, Status, CreatedAt)
                VALUES ({id}, {userId}, 'Expense', 42.5, {bank.Id}, {food.Id}, 'Monthly', '2026-06-15', 'Active', {Now})
                """);

            await migrator.MigrateAsync();
            await using (var context = database.CreateContext(userId, name))
            {
                var kept = await context.Recurrences.SingleAsync();
                Assert.Equal((id, 42.5m, food.Id, null), (kept.Id, kept.Amount, kept.CategoryId!.Value, kept.SavingsBoxId));
            }

            await migrator.MigrateAsync("AddInstallmentPlansAndBudgets");
            Assert.Equal(1, await admin.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM Recurrences").SingleAsync());
        }
        finally
        {
            await admin.Database.EnsureDeletedAsync();
        }
    }

    [Fact]
    public void IndiceDoEncerramento_BateComOTratamentoDeErro()
    {
        using var context = database.CreateContext(null);
        var index = Assert.Single(context.Model.FindEntityType(typeof(SavingsBoxClosure))!.GetIndexes(), i => i.IsUnique);
        Assert.Equal(ExpectedExceptionHandler.SavingsBoxClosureIndex, index.GetDatabaseName());
    }

    /// <summary>
    /// Com qualquer caixinha, desfazer para antes de mudar o banco. Depois do script de tratamento, a migration desce, e
    /// lançamentos e saldos são os mesmos.
    /// </summary>
    [Theory]
    [InlineData("sem movimentações")]
    [InlineData("com movimentações")]
    [InlineData("com saldo inicial")]
    [InlineData("com transferência entre caixinhas")]
    [InlineData("com depósito recorrente")]
    [InlineData("reaberta")]
    public async Task DesfazerMigration_ComCaixinha_ParaSemMudarNada_EDesceDepoisDoTratamento(string scenario)
    {
        var name = $"PFM_{Guid.NewGuid():N}";
        await using var admin = database.CreateContext(null, name);
        var migrator = admin.GetService<IMigrator>();
        try
        {
            await migrator.MigrateAsync("AddSavingsBoxes"); // as migrations seguintes têm as próprias regras de volta
            var userId = await database.CreateUserAsync(name);
            await SeedAsync(userId, name, scenario);
            var before = await SnapshotAsync(admin);

            var ex = await Assert.ThrowsAsync<SqlException>(() => migrator.MigrateAsync("AddInstallmentPlansAndBudgets"));
            Assert.Contains("Nada foi alterado", ex.Message, StringComparison.Ordinal);
            Assert.Equal(before, await SnapshotAsync(admin));
            Assert.EndsWith("_AddSavingsBoxes", (await admin.Database.GetAppliedMigrationsAsync()).Last(), StringComparison.Ordinal);
            await using (var context = database.CreateContext(userId, name))
            {
                Assert.True(await context.SavingsBoxes.AnyAsync());
            }

            await admin.Database.ExecuteSqlRawAsync(await File.ReadAllTextAsync(ReleaseScript()));
            await migrator.MigrateAsync("AddInstallmentPlansAndBudgets");
            Assert.Equal(before, await SnapshotAsync(admin));
            Assert.Equal(0, await ScalarAsync(admin, "SELECT COUNT(*) AS Value FROM FinancialSources WHERE Type NOT IN ('BankAccount', 'Other')"));
            Assert.Equal(0, await ScalarAsync(admin, "SELECT COUNT(*) AS Value FROM sys.tables WHERE name LIKE 'SavingsBox%'"));

            await migrator.MigrateAsync(); // e sobe de novo sobre esses dados
            Assert.Equal(before, await SnapshotAsync(admin));
        }
        finally
        {
            await admin.Database.EnsureDeletedAsync();
        }
    }

    // ---------- Apoio ----------

    private async Task SeedAsync(Guid userId, string databaseName, string scenario)
    {
        var bank = FinancialSource.Create(userId, "Banco", FinancialSourceType.BankAccount, Now);
        var (box, account) = SavingsBox.Create(userId, "Reserva", null, null, null, bank, Today, Now);
        var statement = new SavingsBoxStatement(box, account, []);
        await using var context = database.CreateContext(userId, databaseName);
        context.AddRange(bank, box, account, Transaction.CreateAdjustment(userId, bank, 1_000m, Today, null, false, Today, Now));
        switch (scenario)
        {
            case "com movimentações":
                context.Add(Transaction.CreateDeposit(statement, bank, 100m, Today, null, false, Today, Now));
                context.Add(Transaction.CreateWithdrawal(With(statement, 100m), bank, 30m, Today, null, Today, Now));
                break;
            case "com saldo inicial":
                var opening = Transaction.CreateBoxOpening(statement, 50m, Today, null, Today, Now);
                box.RegisterOpening(opening);
                context.Add(opening);
                break;
            case "com transferência entre caixinhas":
                var (other, otherAccount) = SavingsBox.Create(userId, "Viagem", null, null, null, null, Today, Now);
                context.AddRange(other, otherAccount, Transaction.CreateDeposit(statement, bank, 100m, Today, null, false, Today, Now),
                    Transaction.CreateTransferBetweenBoxes(With(statement, 100m), new SavingsBoxStatement(other, otherAccount, []), 40m, Today, null, Today, Now));
                break;
            case "com depósito recorrente":
                var recurrence = Recurrence.CreateDeposit(statement, bank, 10m, null, RecurrenceFrequency.Monthly, Today, null, Today, Now);
                var pending = Transaction.CreateDeposit(statement, bank, 10m, Today, null, true, Today, Now);
                context.AddRange(recurrence, pending, RecurrenceOccurrence.Generated(recurrence, Today, pending, Now));
                break;
            case "reaberta":
                var closure = statement.Close(false, Now);
                statement.Reopen(closure, Now.AddDays(1));
                context.Add(closure);
                break;
        }

        await context.SaveChangesAsync();
    }

    private static SavingsBoxStatement With(SavingsBoxStatement box, decimal balance) => new(box.Box, box.Account, [new DailyChange(Today, balance)]);

    /// <summary>Fontes (sem o tipo) e lançamentos, linha a linha, direto do banco: vale para as duas versões do esquema.</summary>
    private static async Task<string> SnapshotAsync(AppDbContext admin) => string.Join('\n', (await admin.Database.SqlQueryRaw<string>("""
        SELECT CONCAT_WS('|', Id, UserId, Name COLLATE DATABASE_DEFAULT, ArchivedAt) AS Value FROM FinancialSources
        UNION ALL
        SELECT CONCAT_WS('|', Id, UserId, Type, Status, SourceId, DestinationSourceId, Amount, Date, ReversalOfId) FROM Transactions
        """).ToListAsync()).Order(StringComparer.Ordinal));

    private static Task<int> ScalarAsync(AppDbContext admin, string sql) => admin.Database.SqlQueryRaw<int>(sql).SingleAsync();

    private static string ReleaseScript()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder!.FullName, "PFM.slnx")))
        {
            folder = folder.Parent;
        }

        return Path.Combine(folder.FullName, "scripts", "sql", "release-savings-boxes.sql");
    }

    private async Task AssertRefusedAsync(Guid userId, string constraint, object entity, params object[] others)
    {
        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => database.SaveAsync(userId, entity, others));
        Assert.Contains(constraint, ex.InnerException!.Message, StringComparison.Ordinal);
    }

    private async Task AssertImmutableAsync(Guid userId, Func<AppDbContext, Task> change)
    {
        await using var context = database.CreateContext(userId);
        await change(context);
        await Assert.ThrowsAsync<DomainException>(() => context.SaveChangesAsync());
    }

    private static void Force<T>(object entity, string property, T value) => entity.GetType().GetProperty(property)!.SetValue(entity, value);
}
