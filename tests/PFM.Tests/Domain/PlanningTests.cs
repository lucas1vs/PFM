using PFM.Domain.Accounts;
using PFM.Domain.Budgets;
using PFM.Domain.Categories;
using PFM.Domain.Common;
using PFM.Domain.InstallmentPlans;
using PFM.Domain.Transactions;

namespace PFM.Tests.Domain;

/// <summary>Parcelamentos e orçamento no domínio, sem banco: centavos, calendário, situações e limites.</summary>
public sealed class PlanningTests
{
    private static readonly Guid UserId = Guid.NewGuid();
    private static readonly DateOnly Today = new(2026, 6, 15);
    private static readonly DateTimeOffset Now = new(2026, 6, 15, 15, 0, 0, TimeSpan.Zero);

    private readonly Category _food = Category.CreateGlobal("Alimentação", CategoryKind.Expense, Now);
    private readonly Category _fun = Category.CreateGlobal("Lazer", CategoryKind.Expense, Now);
    private readonly FinancialSource _bank = FinancialSource.Create(UserId, "Banco", FinancialSourceType.BankAccount, Now);

    private (InstallmentPlan Plan, IReadOnlyList<PlanInstallment> Installments) Create(decimal total, int count, DateOnly? first = null, int paid = 0) =>
        InstallmentPlan.Create(UserId, _bank, _food, null, "Curso", null, total, count, first ?? new DateOnly(2026, 7, 10), paid, Today, Now);

    private Transaction Expense(decimal amount) =>
        Transaction.CreateIncomeOrExpense(UserId, TransactionType.Expense, _bank, _food, null, amount, Today, null, false, Today, Now);

    // ---------- Parcelamentos ----------

    [Fact]
    public void Divisao_SempreSomaOTotal_EDifereNoMaximoOsCentavosDaPrimeira()
    {
        foreach (var total in new[] { 0.48m, 1m, 99.99m, 100m, 1234.57m, Transaction.MaxAmount })
        {
            for (var count = 1; count <= InstallmentPlan.MaxInstallments; count++)
            {
                var amounts = Create(total, count).Installments.Select(i => i.Amount).ToList();
                Assert.Equal(total, amounts.Sum());
                Assert.All(amounts, a => Assert.Equal(decimal.Round(a, 2), a));
                Assert.Single(amounts.Skip(1).Append(amounts[^1]).Distinct());
                Assert.InRange(amounts[0] - amounts[^1], 0m, 0.47m);
            }
        }
    }

    [Fact]
    public void Vencimentos_FimDeMes_VoltamAoDiaOriginal_InclusiveEmAnoBissexto()
    {
        var (_, installments) = InstallmentPlan.Create(UserId, _bank, _food, null, "x", null, 400m, 4, new DateOnly(2028, 1, 31), 0,
            new DateOnly(2027, 12, 1), Now);

        Assert.Equal([new(2028, 1, 31), new(2028, 2, 29), new(2028, 3, 31), new DateOnly(2028, 4, 30)], installments.Select(i => i.DueDate));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(49, 0)]
    [InlineData(3, 3)]
    [InlineData(3, -1)]
    public void Criar_QuantidadesInvalidas_Recusa(int count, int paid) =>
        Assert.Throws<DomainException>(() => Create(100m, count, paid: paid));

    [Theory]
    [InlineData("2022-06-14")]
    [InlineData("2027-06-16")]
    public void Criar_PrimeiroVencimentoForaDaFaixa_Recusa(string date) =>
        Assert.Throws<DomainException>(() => Create(100m, 2, DateOnly.Parse(date, System.Globalization.CultureInfo.InvariantCulture)));

    [Fact]
    public void Atrasada_SoDepoisDoVencimento()
    {
        var (plan, installments) = Create(100m, 2, Today);
        var statement = new PlanStatement(plan, installments, []);

        Assert.Equal(InstallmentStatus.Pending, statement.StatusOf(installments[0], Today));
        Assert.Equal(InstallmentStatus.Overdue, statement.StatusOf(installments[0], Today.AddDays(1)));
    }

    [Fact]
    public void Pagamento_DeOutroValor_OuQueNaoEDespesa_Recusa()
    {
        var (plan, installments) = Create(100m, 2);
        var statement = new PlanStatement(plan, installments, []);
        var income = Transaction.CreateIncomeOrExpense(UserId, TransactionType.Income, _bank,
            Category.CreateGlobal("Salário", CategoryKind.Income, Now), null, 50m, Today, null, false, Today, Now);

        Assert.Throws<DomainException>(() => statement.Pay(installments[0], Expense(49.99m), Now));
        Assert.Throws<DomainException>(() => statement.Pay(installments[0], income, Now));
        Assert.Throws<DomainException>(() => statement.PayOff(Expense(100.01m), Now));
        Assert.Equal(50m, statement.Pay(installments[0], Expense(50m), Now).SettledAmount);
    }

    // ---------- Orçamento ----------

    [Theory]
    [InlineData(100, 79.99, BudgetStatus.WithinLimit)]
    [InlineData(100, 80, BudgetStatus.Warning)]
    [InlineData(100, 99.999, BudgetStatus.Warning)]
    [InlineData(100, 100, BudgetStatus.Reached)]
    [InlineData(100, 100.01, BudgetStatus.Exceeded)]
    [InlineData(100, -5, BudgetStatus.WithinLimit)]
    [InlineData(0, 0, BudgetStatus.WithinLimit)]
    [InlineData(0, 0.01, BudgetStatus.Exceeded)]
    public void Situacao_NasFronteiras(decimal limit, decimal realized, BudgetStatus expected) =>
        Assert.Equal(expected, BudgetUsage.Of(limit, realized, withoutIncome: false).Status);

    [Fact]
    public void LimitePercentual_ArredondaParaBaixo_ENuncaPassaDaRenda()
    {
        var budget = new Budget(UserId, new DateOnly(2026, 6, 20), Now);
        Assert.Equal(new DateOnly(2026, 6, 1), budget.Month);
        var items = budget.SetLimits([new(_food, null, 33.33m, null), new(_fun, null, 66.67m, null)], [], Now);

        Assert.Equal([33.32m, 66.66m], items.Select(i => i.LimitFor(99.99m)));
        Assert.Equal(0m, items[0].LimitFor(-10m));
    }

    [Fact]
    public void Limites_AcimaDe100PorCento_OuRepetidos_Recusa()
    {
        var budget = new Budget(UserId, Today, Now);

        Assert.Throws<DomainException>(() => budget.SetLimits([new(_food, null, 60m, null), new(_fun, null, 40.01m, null)], [], Now));
        Assert.Throws<DomainException>(() => budget.SetLimits([new(_food, null, 60m, null), new(_food, null, null, 10m)], [], Now));
        Assert.Throws<DomainException>(() => budget.SetLimits([new(_food, null, 60m, 10m)], [], Now));
        Assert.Equal(2, budget.SetLimits([new(_food, null, 60m, null), new(_fun, null, 40m, null)], [], Now).Count);
    }

    [Fact]
    public void Fechar_NoUltimoDiaDoMes_Recusa_ENoDiaSeguinteAceita()
    {
        var budget = new Budget(UserId, Today, Now);

        Assert.Throws<DomainException>(() => budget.Close([], 0m, new DateOnly(2026, 6, 30), Now));
        budget.Close([], 0m, new DateOnly(2026, 7, 1), Now);
        Assert.True(budget.IsClosed);
    }
}
