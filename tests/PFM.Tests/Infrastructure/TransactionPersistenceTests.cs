using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using PFM.API.ErrorHandling;
using PFM.Domain.Accounts;
using PFM.Domain.Categories;
using PFM.Domain.Common;
using PFM.Domain.Transactions;
using PFM.Infrastructure.Persistence;

namespace PFM.Tests.Infrastructure;

/// <summary>
/// Etapa 2 (movimentações): mapeamento, isolamento e as garantias do próprio banco para lançamentos,
/// no SQL Server real. Onde o domínio já impede o erro, o teste grava por SQL direto (ou força o campo)
/// para provar que o banco, ou o SaveChanges, recusa sozinho.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class TransactionPersistenceTests(SqlServerFixture database)
{
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private sealed record Setup(Guid UserId, FinancialSource Bank, FinancialSource Wallet, Category Food);

    private async Task<Setup> SetupAsync()
    {
        var userId = await database.CreateUserAsync();
        var bank = FinancialSource.Create(userId, "Banco", FinancialSourceType.BankAccount, Now);
        var wallet = FinancialSource.Create(userId, "Carteira", FinancialSourceType.Cash, Now);
        var food = Category.Create(userId, "Comida", CategoryKind.Expense, Now);
        await database.SaveAsync(userId, bank, wallet, food);
        return new Setup(userId, bank, wallet, food);
    }

    private static Transaction Expense(Setup s, decimal amount = 42.50m, bool pending = false) =>
        Transaction.CreateIncomeOrExpense(s.UserId, TransactionType.Expense, s.Bank, s.Food, null, amount, Today, "Mercado", pending, Today, Now);

    // ---------- Mapeamento ----------

    [Fact]
    public async Task Lancamentos_SaoGravadosELidosComTodosOsCampos()
    {
        var s = await SetupAsync();
        var expense = Expense(s);
        var transfer = Transaction.CreateTransfer(s.UserId, s.Bank, s.Wallet, 100m, Today, null, pending: true, Today.AddDays(1), Now);
        var adjustment = Transaction.CreateAdjustment(s.UserId, s.Wallet, -12.34m, Today, "Acerto", false, Today, Now);
        await database.SaveAsync(s.UserId, expense, transfer, adjustment);

        await using var context = database.CreateContext(s.UserId);
        var loaded = await context.Transactions.AsNoTracking().ToDictionaryAsync(t => t.Id);

        var e = loaded[expense.Id];
        Assert.Equal((TransactionType.Expense, TransactionStatus.Confirmed, 42.50m, Today, "Mercado", s.Bank.Id, (Guid?)s.Food.Id),
            (e.Type, e.Status, e.Amount, e.Date, e.Description, e.SourceId, e.CategoryId));
        Assert.NotNull(e.ConfirmedAt);
        Assert.Equal((TransactionStatus.Pending, (Guid?)s.Wallet.Id), (loaded[transfer.Id].Status, loaded[transfer.Id].DestinationSourceId));
        Assert.Equal(-12.34m, loaded[adjustment.Id].Amount);

        var version = context.Entry(await context.Transactions.SingleAsync(t => t.Id == expense.Id))
            .Property<byte[]>("Version").CurrentValue;
        Assert.NotNull(version);
    }

    // ---------- Isolamento ----------

    [Fact]
    public async Task LancamentoDeOutroUsuario_NaoAparece_ENaoPodeSerGravadoEmNomeDele()
    {
        var alice = await SetupAsync();
        var expense = await database.SaveAsync(alice.UserId, Expense(alice));
        var bob = await database.CreateUserAsync();

        await using (var bobContext = database.CreateContext(bob))
        {
            Assert.Empty(await bobContext.Transactions.ToListAsync());
            Assert.Null(await bobContext.Transactions.FindAsync(expense.Id));
        }

        // Bob logado tentando gravar um lançamento com dono Alice.
        await Assert.ThrowsAsync<OwnershipViolationException>(() => database.SaveAsync(bob, Expense(alice)));
    }

    [Fact]
    public async Task FkComposta_ImpedeLancamentoNaFonteDeOutroUsuario_MesmoPorSqlDireto()
    {
        var alice = await SetupAsync();
        var bob = await SetupAsync();

        var source = await Assert.ThrowsAsync<SqlException>(() =>
            InsertAsync(bob.UserId, "Adjustment", "Confirmed", 10m, sourceId: alice.Bank.Id));
        var destination = await Assert.ThrowsAsync<SqlException>(() =>
            InsertAsync(bob.UserId, "Transfer", "Confirmed", 10m, sourceId: bob.Bank.Id, destinationId: alice.Bank.Id));

        Assert.Contains("FK_Transactions_FinancialSources_UserId_SourceId", source.Message, StringComparison.Ordinal);
        Assert.Contains("FK_Transactions_FinancialSources_UserId_DestinationSourceId", destination.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CategoriaDeOutroUsuario_ERecusadaNoSaveChanges_EGlobalEhAceita()
    {
        var alice = await SetupAsync();
        var bob = await SetupAsync();
        var global = await database.CreateGlobalCategoryAsync($"Global {Guid.NewGuid():N}"[..30], CategoryKind.Expense);

        var withBobCategory = Expense(alice);
        Force(withBobCategory, nameof(Transaction.CategoryId), (Guid?)bob.Food.Id);
        await Assert.ThrowsAsync<OwnershipViolationException>(() => database.SaveAsync(alice.UserId, withBobCategory));

        var withGlobal = Transaction.CreateIncomeOrExpense(alice.UserId, TransactionType.Expense, alice.Bank, global, null, 5m, Today, null, false, Today, Now);
        await database.SaveAsync(alice.UserId, withGlobal);

        // Recategorizar (Modified) para a categoria de outro usuário também é recusado.
        await using var context = database.CreateContext(alice.UserId);
        var tracked = await context.Transactions.SingleAsync(t => t.Id == withGlobal.Id);
        Force(tracked, nameof(Transaction.CategoryId), (Guid?)bob.Food.Id);
        await Assert.ThrowsAsync<OwnershipViolationException>(() => context.SaveChangesAsync());
    }

    // ---------- Regras garantidas pelo banco ----------

    public static TheoryData<string, string, string, decimal, bool, string> InvalidRows => new()
    {
        // tipo, situação, constraint esperada, valor, com categoria, descrição do caso
        { "Expense", "Confirmed", "CK_Transactions_Category", 10m, false, "despesa sem categoria" },
        { "Adjustment", "Confirmed", "CK_Transactions_Category", 10m, true, "ajuste com categoria" },
        { "Expense", "Confirmed", "CK_Transactions_Amount", 0m, true, "despesa com valor zero" },
        { "Income", "Confirmed", "CK_Transactions_Amount", -5m, true, "receita negativa" },
        { "Adjustment", "Confirmed", "CK_Transactions_Amount", 0m, false, "ajuste zero" },
        { "Loan", "Confirmed", "CK_Transactions_", 10m, false, "tipo inexistente (também viola a regra de categoria; vale a primeira que o SQL Server reportar)" },
        { "Adjustment", "Paid", "CK_Transactions_Status", 10m, false, "situação inexistente" },
    };

    [Theory]
    [MemberData(nameof(InvalidRows))]
    public async Task Banco_RecusaLinhaInvalida_MesmoPorSqlDireto(string type, string status, string constraint, decimal amount, bool withCategory, string scenario)
    {
        var s = await SetupAsync();

        var ex = await Assert.ThrowsAsync<SqlException>(() =>
            InsertAsync(s.UserId, type, status, amount, s.Bank.Id, categoryId: withCategory ? s.Food.Id : null));

        Assert.True(ex.Message.Contains(constraint, StringComparison.Ordinal), $"{scenario}: {ex.Message}");
    }

    [Fact]
    public async Task Banco_RecusaTransferenciaParaAMesmaFonte_EConfirmadoSemDataDeConfirmacao()
    {
        var s = await SetupAsync();

        var sameSource = await Assert.ThrowsAsync<SqlException>(() =>
            InsertAsync(s.UserId, "Transfer", "Confirmed", 10m, s.Bank.Id, destinationId: s.Bank.Id));
        var noConfirmedAt = await Assert.ThrowsAsync<SqlException>(() =>
            InsertAsync(s.UserId, "Adjustment", "Confirmed", 10m, s.Bank.Id, confirmedAt: false));

        Assert.Contains("CK_Transactions_Destination", sameSource.Message, StringComparison.Ordinal);
        Assert.Contains("CK_Transactions_StatusDates", noConfirmedAt.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SaveChanges_RecusaMudarValorDeConfirmado_ETipo_MasPermiteEditarPrevisto()
    {
        var s = await SetupAsync();
        var confirmed = Expense(s);
        var pending = Expense(s, pending: true);
        await database.SaveAsync(s.UserId, confirmed, pending);

        await using (var context = database.CreateContext(s.UserId))
        {
            Force(await context.Transactions.SingleAsync(t => t.Id == confirmed.Id), nameof(Transaction.Amount), 1m);
            Assert.Equal("Valor, data e fonte só podem ser alterados em lançamento previsto.",
                (await Assert.ThrowsAsync<DomainException>(() => context.SaveChangesAsync())).Message);
        }

        await using (var context = database.CreateContext(s.UserId))
        {
            Force(await context.Transactions.SingleAsync(t => t.Id == pending.Id), nameof(Transaction.Type), TransactionType.Income);
            Assert.Equal("O tipo, o vínculo de estorno e a fatura de um lançamento não podem ser alterados.",
                (await Assert.ThrowsAsync<DomainException>(() => context.SaveChangesAsync())).Message);
        }

        await using (var context = database.CreateContext(s.UserId))
        {
            var tracked = await context.Transactions.SingleAsync(t => t.Id == pending.Id);
            var bank = await context.FinancialSources.SingleAsync(x => x.Id == s.Bank.Id);
            var food = await context.Categories.SingleAsync(x => x.Id == s.Food.Id);
            tracked.EditPending(bank, null, food, null, 99.99m, Today, "Editado");
            await context.SaveChangesAsync();
        }

        await using var check = database.CreateContext(s.UserId);
        Assert.Equal(99.99m, (await check.Transactions.SingleAsync(t => t.Id == pending.Id)).Amount);
    }

    // ---------- Concorrência ----------

    [Fact]
    public async Task EdicaoSimultanea_ASegundaGravacaoFalha_EViraConflito409()
    {
        var s = await SetupAsync();
        var expense = await database.SaveAsync(s.UserId, Expense(s));

        await using var first = database.CreateContext(s.UserId);
        await using var second = database.CreateContext(s.UserId);
        var a = await first.Transactions.SingleAsync(t => t.Id == expense.Id);
        var b = await second.Transactions.SingleAsync(t => t.Id == expense.Id);

        a.Describe("Primeira");
        await first.SaveChangesAsync();
        b.Describe("Segunda");
        var ex = await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());

        var problem = ExpectedExceptionHandler.Classify(ex);
        Assert.Equal((409, ExpectedExceptionHandler.ConcurrentEditDetail), (problem?.Status, problem?.Detail));
    }

    [Fact]
    public async Task EstornosSimultaneos_SoUmPassa_PelaVersaoDoOriginal()
    {
        var s = await SetupAsync();
        var expense = await database.SaveAsync(s.UserId, Expense(s));

        await using var first = database.CreateContext(s.UserId);
        await using var second = database.CreateContext(s.UserId);
        var a = await first.Transactions.SingleAsync(t => t.Id == expense.Id);
        var b = await second.Transactions.SingleAsync(t => t.Id == expense.Id);

        first.Transactions.Add(a.Reverse(Today, null, Today, Now));
        await first.SaveChangesAsync();
        second.Transactions.Add(b.Reverse(Today, null, Today, Now));

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());
        await using var check = database.CreateContext(s.UserId);
        Assert.Single(await check.Transactions.Where(t => t.ReversalOfId == expense.Id).ToListAsync());
    }

    [Fact]
    public async Task SegundoEstornoDoMesmoLancamento_ERecusadoPeloIndiceUnico_EVira409()
    {
        var s = await SetupAsync();
        var expense = Expense(s);
        var reversal = expense.Reverse(Today, null, Today, Now);
        await database.SaveAsync(s.UserId, expense, reversal);

        // Um segundo estorno gravado pelo EF, sem passar pelo original (que já está marcado como estornado).
        var another = Expense(s);
        var forged = another.Reverse(Today, null, Today, Now);
        Force(forged, nameof(Transaction.ReversalOfId), (Guid?)expense.Id);

        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => database.SaveAsync(s.UserId, another, forged));

        Assert.Contains(ExpectedExceptionHandler.ReversalIndex, ex.InnerException!.Message, StringComparison.Ordinal);
        var problem = ExpectedExceptionHandler.Classify(ex);
        Assert.Equal((409, ExpectedExceptionHandler.AlreadyReversedDetail), (problem?.Status, problem?.Detail));
    }

    [Fact]
    public async Task IndiceDeEstorno_DoHandler_BateComOModelo()
    {
        await using var context = database.CreateContext(currentUserId: null);
        var index = context.Model.FindEntityType(typeof(Transaction))!.GetIndexes()
            .Single(i => i.Properties.Select(p => p.Name).SequenceEqual([nameof(Transaction.ReversalOfId)]));

        Assert.True(index.IsUnique);
        Assert.Equal(ExpectedExceptionHandler.ReversalIndex, index.GetDatabaseName());
    }

    // ---------- Apoio ----------

    /// <summary>Muda uma propriedade de setter privado: simula um bug (ou ataque) que o domínio não deixaria passar.</summary>
    private static void Force<T>(Transaction transaction, string property, T value) =>
        typeof(Transaction).GetProperty(property)!.SetValue(transaction, value);

    /// <summary>INSERT direto, sem o domínio nem o SaveChanges: só as regras do banco valem.</summary>
    private async Task InsertAsync(
        Guid userId, string type, string status, decimal amount, Guid sourceId,
        Guid? destinationId = null, Guid? categoryId = null, bool confirmedAt = true)
    {
        await using var context = database.CreateContext(currentUserId: null);
        await context.Database.ExecuteSqlAsync($"""
            INSERT INTO Transactions (Id, UserId, Type, Status, Amount, Date, SourceId, DestinationSourceId, CategoryId, ConfirmedAt, CreatedAt)
            VALUES ({Guid.NewGuid()}, {userId}, {type}, {status}, {amount}, {Today}, {sourceId}, {destinationId}, {categoryId},
                    {(status == "Confirmed" && confirmedAt ? Now : (DateTimeOffset?)null)}, {Now})
            """);
    }
}
