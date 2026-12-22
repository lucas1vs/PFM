using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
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

        await using var other = database.CreateContext(await database.CreateUserAsync());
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

    // ---------- Apoio ----------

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
