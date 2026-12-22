using Microsoft.EntityFrameworkCore;
using PFM.API.ErrorHandling;
using PFM.Domain.Accounts;
using PFM.Domain.Budgets;
using PFM.Domain.Categories;
using PFM.Domain.Common;
using PFM.Domain.InstallmentPlans;
using PFM.Domain.Transactions;
using PFM.Infrastructure.Persistence;

namespace PFM.Tests.Infrastructure;

/// <summary>
/// Parcelamentos e orçamento no SQL Server real: o que o banco e o SaveChanges recusam sozinhos, mesmo que o domínio
/// deixasse passar (o teste força o campo).
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class PlanningPersistenceTests(SqlServerFixture database)
{
    private static readonly DateOnly Today = new(2026, 6, 15);
    private static readonly DateTimeOffset Now = new(2026, 6, 15, 15, 0, 0, TimeSpan.Zero);

    private sealed record Setup(Guid UserId, Category Food, FinancialSource Bank, InstallmentPlan Plan, PlanInstallment First, Budget Budget);

    private async Task<Setup> SetupAsync()
    {
        var userId = await database.CreateUserAsync();
        var food = Category.Create(userId, "Comida", CategoryKind.Expense, Now);
        var bank = FinancialSource.Create(userId, "Banco", FinancialSourceType.BankAccount, Now);
        var (plan, installments) = NewPlan(userId, bank, food);
        var budget = new Budget(userId, new DateOnly(2026, 5, 1), Now);
        var items = budget.SetLimits([new(food, null, 10m, null)], [], Now);
        await database.SaveAsync(userId, food, bank, plan, budget, items[0], installments[0], installments[1]);
        return new Setup(userId, food, bank, plan, installments[0], budget);
    }

    private static (InstallmentPlan Plan, IReadOnlyList<PlanInstallment> Installments) NewPlan(Guid userId, FinancialSource bank, Category food) =>
        InstallmentPlan.Create(userId, bank, food, null, "Curso", null, 100m, 2, Today, 0, Today, Now);

    private static (Transaction Expense, InstallmentPayment Payment) Pay(Setup s)
    {
        var expense = Transaction.CreateIncomeOrExpense(s.UserId, TransactionType.Expense, s.Bank, s.Food, null, 50m, Today, null, false, Today, Now);
        return (expense, new PlanStatement(s.Plan, [s.First], []).Pay(s.First, expense, Now));
    }

    [Fact]
    public async Task FksCompostas_RecusamVinculoComDadosDeOutroUsuario()
    {
        var alice = await SetupAsync();
        var bob = await SetupAsync();

        var (plan, installments) = NewPlan(bob.UserId, bob.Bank, bob.Food);
        Force(plan, nameof(InstallmentPlan.SourceId), alice.Bank.Id);
        await AssertRefusedAsync(bob.UserId, "FK_InstallmentPlans_FinancialSources_UserId_SourceId", plan, [.. installments]);

        var (expense, payment) = Pay(bob);
        Force(payment, nameof(InstallmentPayment.PlanId), alice.Plan.Id);
        await AssertRefusedAsync(bob.UserId, "FK_InstallmentPayments_PlanInstallments_UserId_PlanId_InstallmentId", expense, payment);

        var (aliceExpense, _) = Pay(alice);
        await database.SaveAsync(alice.UserId, aliceExpense);
        var (_, stolen) = Pay(bob);
        Force(stolen, nameof(InstallmentPayment.TransactionId), aliceExpense.Id);
        await AssertRefusedAsync(bob.UserId, "FK_InstallmentPayments_Transactions_UserId_TransactionId", stolen);

        var item = new Budget(bob.UserId, Today, Now).SetLimits([new(bob.Food, null, 10m, null)], [], Now)[0];
        Force(item, nameof(BudgetItem.BudgetId), alice.Budget.Id);
        await AssertRefusedAsync(bob.UserId, "FK_BudgetItems_Budgets_UserId_BudgetId", item);
    }

    [Fact]
    public async Task CategoriaDeOutroUsuario_ORecusa()
    {
        var alice = await SetupAsync();
        var bob = await SetupAsync();

        var (plan, installments) = NewPlan(bob.UserId, bob.Bank, bob.Food);
        Force(plan, nameof(InstallmentPlan.CategoryId), alice.Food.Id);
        await Assert.ThrowsAsync<OwnershipViolationException>(() => database.SaveAsync(bob.UserId, plan, [.. installments]));

        var budget = new Budget(bob.UserId, Today, Now);
        var item = budget.SetLimits([new(bob.Food, null, 10m, null)], [], Now)[0];
        Force(item, nameof(BudgetItem.CategoryId), alice.Food.Id);
        await Assert.ThrowsAsync<OwnershipViolationException>(() => database.SaveAsync(bob.UserId, budget, item));
    }

    [Fact]
    public async Task Orcamento_MesRepetido_ECategoriaRepetida_OBancoRecusa_EOHandlerResponde409()
    {
        var s = await SetupAsync();

        var month = await AssertRefusedAsync(s.UserId, "IX_Budgets_UserId_Month", new Budget(s.UserId, s.Budget.Month, Now));
        Assert.Equal(409, ExpectedExceptionHandler.Classify(month)?.Status);

        var again = s.Budget.SetLimits([new(s.Food, null, null, 10m)], [], Now)[0];
        var category = await AssertRefusedAsync(s.UserId, "IX_BudgetItems_BudgetId_CategoryId", again);
        Assert.Equal(409, ExpectedExceptionHandler.Classify(category)?.Status);

        var first = s.Budget.Close([], 0m, Today, Now).Closure;
        await database.SaveAsync(s.UserId, first);
        Force<DateTimeOffset?>(s.Budget, nameof(Budget.ClosedAt), null);
        var second = s.Budget.Close([], 0m, Today, Now).Closure;
        Assert.Equal(409, ExpectedExceptionHandler.Classify(await AssertRefusedAsync(s.UserId, "IX_BudgetClosures_BudgetId", second))?.Status);
    }

    [Fact]
    public async Task IndicesDoOrcamento_BatemComOModelo()
    {
        await using var context = database.CreateContext(null);
        var indexes = new[] { typeof(Budget), typeof(BudgetItem), typeof(BudgetClosure) }
            .SelectMany(t => context.Model.FindEntityType(t)!.GetIndexes()).Where(i => i.IsUnique).Select(i => i.GetDatabaseName()!);
        Assert.Equal(ExpectedExceptionHandler.BudgetIndexes.Order(), indexes.Order());
    }

    [Fact]
    public async Task ItemComPercentualEValor_OBancoRecusa()
    {
        var s = await SetupAsync();
        var budget = new Budget(s.UserId, Today, Now);
        var item = budget.SetLimits([new(s.Food, null, 10m, null)], [], Now)[0];
        Force<decimal?>(item, nameof(BudgetItem.FixedAmount), 5m);
        await AssertRefusedAsync(s.UserId, "CK_BudgetItems_Limit", budget, item);
    }

    [Fact]
    public async Task ParcelasQueNaoSomamOTotal_OuFaltando_OSaveChangesRecusa()
    {
        var s = await SetupAsync();

        var (wrong, installments) = NewPlan(s.UserId, s.Bank, s.Food);
        Force(installments[0], nameof(PlanInstallment.Amount), 49.99m);
        await Assert.ThrowsAsync<DomainException>(() => database.SaveAsync(s.UserId, wrong, [.. installments]));

        var (missing, _) = NewPlan(s.UserId, s.Bank, s.Food);
        await Assert.ThrowsAsync<DomainException>(() => database.SaveAsync(s.UserId, missing));
    }

    [Fact]
    public async Task Historico_NaoMudaNemEApagado_NemPeloChangeTracker()
    {
        var s = await SetupAsync();
        var (expense, payment) = Pay(s);
        var (closure, _) = s.Budget.Close([], 0m, Today, Now);
        await database.SaveAsync(s.UserId, expense, payment, closure);

        await AssertImmutableAsync(s.UserId, async db => db.Entry(await db.InstallmentPlans.SingleAsync()).Property(p => p.OriginalAmount).CurrentValue = 1m);
        await AssertImmutableAsync(s.UserId, async db => db.Entry(await db.InstallmentPayments.SingleAsync()).Property(p => p.SettledAmount).CurrentValue = 1m);
        await AssertImmutableAsync(s.UserId, async db => db.Remove(await db.InstallmentPayments.SingleAsync()));
        await AssertImmutableAsync(s.UserId, async db => db.Remove(await db.PlanInstallments.FirstAsync(i => i.Number == 2)));
        await AssertImmutableAsync(s.UserId, async db => db.Entry(await db.BudgetClosures.SingleAsync()).Property(c => c.Income).CurrentValue = 1m);
        await AssertImmutableAsync(s.UserId, async db => db.Remove(await db.BudgetClosures.SingleAsync()));
    }

    [Fact]
    public async Task Tudo_SoApareceParaODono()
    {
        var s = await SetupAsync();
        var (expense, payment) = Pay(s);
        await database.SaveAsync(s.UserId, expense, payment);

        await using var other = database.CreateContext(await database.CreateUserAsync());
        Assert.False(await other.InstallmentPlans.AnyAsync() || await other.PlanInstallments.AnyAsync() || await other.InstallmentPayments.AnyAsync()
            || await other.InstallmentChanges.AnyAsync() || await other.Budgets.AnyAsync() || await other.BudgetItems.AnyAsync()
            || await other.BudgetClosures.AnyAsync() || await other.BudgetClosureItems.AnyAsync());
    }

    // ---------- Apoio ----------

    private async Task<DbUpdateException> AssertRefusedAsync(Guid userId, string constraint, object entity, params object[] others)
    {
        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => database.SaveAsync(userId, entity, others));
        Assert.Contains(constraint, ex.InnerException!.Message, StringComparison.Ordinal);
        return ex;
    }

    private async Task AssertImmutableAsync(Guid userId, Func<AppDbContext, Task> change)
    {
        await using var context = database.CreateContext(userId);
        await change(context);
        await Assert.ThrowsAsync<DomainException>(() => context.SaveChangesAsync());
    }

    private static void Force<T>(object entity, string property, T value) => entity.GetType().GetProperty(property)!.SetValue(entity, value);
}
