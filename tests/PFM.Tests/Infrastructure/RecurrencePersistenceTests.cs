using Microsoft.EntityFrameworkCore;
using PFM.API.ErrorHandling;
using PFM.Domain.Accounts;
using PFM.Domain.Categories;
using PFM.Domain.Recurrences;
using PFM.Domain.Transactions;
using PFM.Infrastructure.Persistence;

namespace PFM.Tests.Infrastructure;

/// <summary>
/// Recorrências no SQL Server real: mapeamento, isolamento e as garantias do próprio banco (FKs compostas com
/// o dono, índices únicos das ocorrências). Onde o domínio já impede o erro, o teste força o campo para provar
/// que o banco recusa sozinho.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class RecurrencePersistenceTests(SqlServerFixture database)
{
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private sealed record Setup(Guid UserId, FinancialSource Bank, Category Food, Recurrence Recurrence);

    private async Task<Setup> SetupAsync()
    {
        var userId = await database.CreateUserAsync();
        var bank = FinancialSource.Create(userId, "Banco", FinancialSourceType.BankAccount, Now);
        var food = Category.Create(userId, "Comida", CategoryKind.Expense, Now);
        var recurrence = Recurrence.Create(userId, TransactionType.Expense, bank, food, null, 10m, "Almoço",
            RecurrenceFrequency.Daily, Today, null, Today, Now);
        await database.SaveAsync(userId, bank, food, recurrence);
        return new Setup(userId, bank, food, recurrence);
    }

    private static Transaction Pending(Setup s, DateOnly date) =>
        Transaction.CreateIncomeOrExpense(s.UserId, TransactionType.Expense, s.Bank, s.Food, null, 10m, date, "Almoço", true, Today, Now);

    [Fact]
    public async Task RecorrenciaEOcorrencias_SaoGravadasELidas_SoPeloDono()
    {
        var s = await SetupAsync();
        var transaction = Pending(s, Today);
        var occurrence = RecurrenceOccurrence.Generated(s.Recurrence, Today, transaction, Now);
        await database.SaveAsync(s.UserId, transaction, occurrence);

        await using (var context = database.CreateContext(s.UserId))
        {
            var r = await context.Recurrences.AsNoTracking().SingleAsync(x => x.Id == s.Recurrence.Id);
            Assert.Equal((TransactionType.Expense, 10m, "Almoço", RecurrenceFrequency.Daily, Today, RecurrenceStatus.Active, s.Bank.Id, s.Food.Id),
                (r.Type, r.Amount, r.Description, r.Frequency, r.StartDate, r.Status, r.SourceId, r.CategoryId));
            var o = await context.RecurrenceOccurrences.AsNoTracking().SingleAsync(x => x.Id == occurrence.Id);
            Assert.Equal((s.Recurrence.Id, Today, (Guid?)transaction.Id), (o.RecurrenceId, o.ScheduledDate, o.TransactionId));
        }

        var other = await database.CreateUserAsync();
        await using var otherContext = database.CreateContext(other);
        Assert.False(await otherContext.Recurrences.AnyAsync(x => x.Id == s.Recurrence.Id));
        Assert.False(await otherContext.RecurrenceOccurrences.AnyAsync(x => x.Id == occurrence.Id));
    }

    [Fact]
    public async Task Ocorrencia_NaRecorrenciaDeOutroUsuario_OBancoRecusa()
    {
        var alice = await SetupAsync();
        var bob = await SetupAsync();

        var forged = RecurrenceOccurrence.SkippedInAdvance(bob.Recurrence, Today.AddDays(40), Now);
        Force(forged, nameof(RecurrenceOccurrence.RecurrenceId), alice.Recurrence.Id);

        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => database.SaveAsync(bob.UserId, forged));
        Assert.Contains("FK_RecurrenceOccurrences_Recurrences_UserId_RecurrenceId", ex.InnerException!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Ocorrencia_ApontandoLancamentoDeOutroUsuario_OBancoRecusa()
    {
        var alice = await SetupAsync();
        var bob = await SetupAsync();
        var aliceTransaction = await database.SaveAsync(alice.UserId, Pending(alice, Today));

        var bobTransaction = Pending(bob, Today);
        var forged = RecurrenceOccurrence.Generated(bob.Recurrence, Today, bobTransaction, Now);
        Force(forged, nameof(RecurrenceOccurrence.TransactionId), (Guid?)aliceTransaction.Id);

        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => database.SaveAsync(bob.UserId, bobTransaction, forged));
        Assert.Contains("FK_RecurrenceOccurrences_Transactions_UserId_TransactionId", ex.InnerException!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MesmaDataProgramadaDuasVezes_OBancoRecusa_EOHandlerResponde409()
    {
        var s = await SetupAsync();
        var first = Pending(s, Today);
        await database.SaveAsync(s.UserId, first, RecurrenceOccurrence.Generated(s.Recurrence, Today, first, Now));

        var second = Pending(s, Today);
        var ex = await Assert.ThrowsAsync<DbUpdateException>(() =>
            database.SaveAsync(s.UserId, second, RecurrenceOccurrence.Generated(s.Recurrence, Today, second, Now)));

        Assert.Contains(RecurrenceOccurrenceIndex(nameof(RecurrenceOccurrence.ScheduledDate)), ex.InnerException!.Message, StringComparison.Ordinal);
        var problem = ExpectedExceptionHandler.Classify(ex);
        Assert.Equal((409, ExpectedExceptionHandler.ConcurrentGenerationDetail), (problem?.Status, problem?.Detail));
    }

    [Fact]
    public async Task MesmoLancamentoEmDuasOcorrencias_OBancoRecusa_EOHandlerResponde409()
    {
        var s = await SetupAsync();
        var transaction = Pending(s, Today);
        await database.SaveAsync(s.UserId, transaction, RecurrenceOccurrence.Generated(s.Recurrence, Today, transaction, Now));

        var reused = RecurrenceOccurrence.Generated(s.Recurrence, Today.AddDays(1), transaction, Now);
        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => database.SaveAsync(s.UserId, reused));

        Assert.Contains(RecurrenceOccurrenceIndex(nameof(RecurrenceOccurrence.TransactionId)), ex.InnerException!.Message, StringComparison.Ordinal);
        Assert.Equal(409, ExpectedExceptionHandler.Classify(ex)?.Status);
    }

    [Fact]
    public async Task VariasDatasIgnoradasSemLancamento_SaoPermitidas()
    {
        var s = await SetupAsync();

        await database.SaveAsync(s.UserId,
            RecurrenceOccurrence.SkippedInAdvance(s.Recurrence, Today.AddDays(40), Now),
            RecurrenceOccurrence.SkippedInAdvance(s.Recurrence, Today.AddDays(41), Now));

        await using var context = database.CreateContext(s.UserId);
        Assert.Equal(2, await context.RecurrenceOccurrences.CountAsync(o => o.TransactionId == null));
    }

    [Fact]
    public async Task Recorrencia_ComFonteDeOutroUsuario_OBancoRecusa()
    {
        var alice = await SetupAsync();
        var bob = await SetupAsync();

        var forged = Recurrence.Create(bob.UserId, TransactionType.Expense, bob.Bank, bob.Food, null, 10m, null,
            RecurrenceFrequency.Monthly, Today, null, Today, Now);
        typeof(Recurrence).GetProperty(nameof(Recurrence.SourceId))!.SetValue(forged, alice.Bank.Id);

        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => database.SaveAsync(bob.UserId, forged));
        Assert.Contains("FK_Recurrences_FinancialSources_UserId_SourceId", ex.InnerException!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Recorrencia_ComCategoriaDeOutroUsuario_OSaveChangesRecusa()
    {
        var alice = await SetupAsync();
        var bob = await SetupAsync();

        var forged = Recurrence.Create(bob.UserId, TransactionType.Expense, bob.Bank, bob.Food, null, 10m, null,
            RecurrenceFrequency.Monthly, Today, null, Today, Now);
        typeof(Recurrence).GetProperty(nameof(Recurrence.CategoryId))!.SetValue(forged, alice.Food.Id);

        await Assert.ThrowsAsync<OwnershipViolationException>(() => database.SaveAsync(bob.UserId, forged));

        await using var context = database.CreateContext(bob.UserId);
        Assert.False(await context.Recurrences.AnyAsync(r => r.Id == forged.Id));
    }

    [Fact]
    public void IndicesDasOcorrencias_DoHandler_BatemComOModelo()
    {
        Assert.Equal(
            new[] { RecurrenceOccurrenceIndex(nameof(RecurrenceOccurrence.ScheduledDate)), RecurrenceOccurrenceIndex(nameof(RecurrenceOccurrence.TransactionId)) }.Order(),
            ExpectedExceptionHandler.OccurrenceIndexes.Order());
    }

    [Fact]
    public async Task TabelaTransactions_NaoTemColunaDeRecorrencia()
    {
        await using var context = database.CreateContext(currentUserId: null);
        var columns = await context.Database
            .SqlQuery<string>($"SELECT COLUMN_NAME AS [Value] FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'Transactions'")
            .ToListAsync();

        // CardInvoiceId é do módulo de cartões; nenhuma coluna aponta para recorrência ou ocorrência.
        Assert.Equal(
            ["Amount", "CanceledAt", "CardInvoiceId", "CategoryId", "ConfirmedAt", "CreatedAt", "Date", "Description", "DestinationSourceId",
             "Id", "ReversalOfId", "ReversedAt", "SourceId", "Status", "Type", "UserId", "Version"],
            columns.Order());
    }

    // ---------- Apoio ----------

    /// <summary>Nome no modelo do índice único das ocorrências sobre a propriedade (a última do índice).</summary>
    private string RecurrenceOccurrenceIndex(string lastProperty)
    {
        using var context = database.CreateContext(currentUserId: null);
        var index = context.Model.FindEntityType(typeof(RecurrenceOccurrence))!.GetIndexes()
            .Single(i => i.IsUnique && i.Properties[^1].Name == lastProperty);
        return index.GetDatabaseName()!;
    }

    private static void Force<T>(RecurrenceOccurrence occurrence, string property, T value) =>
        typeof(RecurrenceOccurrence).GetProperty(property)!.SetValue(occurrence, value);
}
