using PFM.Application.Reports;
using PFM.Application.SavingsBoxes;
using PFM.Domain.Accounts;
using PFM.Domain.Budgets;

namespace PFM.Application.Dashboard;

/// <summary>GET /dashboard/overview: <c>year</c> e <c>month</c> juntos, ou nenhum (mês atual).</summary>
public sealed record DashboardOverviewQuery(int? Year, int? Month)
{
    public const int MinYear = 2000;
    public const int MaxYear = 2099;
}

/// <summary>
/// Visão consolidada, em duas partes que não se misturam: <c>Period</c> é o mês pedido; <c>Current</c> é a situação de
/// hoje, e é a mesma qualquer que seja o mês.
/// </summary>
public sealed record DashboardOverviewResponse(DashboardPeriod Period, DashboardCurrent Current);

/// <summary>
/// O mês (<c>AAAA-MM</c>). <c>IsPartial</c>: ainda não terminou, e a comparação com o anterior é com um mês inteiro.
/// <c>Budget</c> é <c>null</c> se o mês não tem orçamento.
/// </summary>
public sealed record DashboardPeriod(string Month, bool IsPartial, DashboardSummary Summary, DashboardBudget? Budget);

/// <summary>
/// Receitas, despesas e resultado do resumo mensal. <c>Pending</c> (previstos) é à parte e não entra em <c>Realized</c> nem na
/// comparação.
/// </summary>
public sealed record DashboardSummary(RealizedSummary Realized, PendingSummary Pending, DashboardComparison Previous);

/// <summary>Realizado do mês anterior e a variação dele para o mês pedido.</summary>
public sealed record DashboardComparison(
    string Month, RealizedSummary Realized, ExpenseChange IncomeChange, ExpenseChange ExpensesChange, ExpenseChange ResultChange);

/// <summary>
/// Orçamento do mês. <c>Realized</c> é o gasto nas categorias com limite; <c>RealizedWithoutBudget</c>, nas outras.
/// </summary>
public sealed record DashboardBudget(
    bool IsClosed, decimal Planned, decimal Realized, decimal RealizedWithoutBudget, IReadOnlyList<DashboardBudgetItem> Items);

/// <summary>
/// Uma categoria: limite em percentual da renda (<c>Percent</c>) ou fixo (<c>FixedAmount</c>). <c>Status</c> indica se está perto
/// do limite (<c>Warning</c>), nele (<c>Reached</c>) ou acima (<c>Exceeded</c>).
/// </summary>
public sealed record DashboardBudgetItem(
    Guid CategoryId,
    string Name,
    Guid? ParentCategoryId,
    decimal? Percent,
    decimal? FixedAmount,
    decimal Limit,
    decimal Realized,
    decimal? ConsumedPercent,
    decimal Remaining,
    BudgetStatus Status);

/// <summary>Situação em <c>ReferenceDate</c> (hoje, no horário de Brasília).</summary>
public sealed record DashboardCurrent(
    DateOnly ReferenceDate,
    DashboardAvailability Availability,
    DashboardCommitments Commitments,
    DashboardSavingsBoxes SavingsBoxes,
    DashboardNetWorth NetWorth);

/// <summary>
/// Onde está o dinheiro. <c>FreeMoney</c> e <c>Benefits</c> (VR, VA e VT) são os saldos das fontes, e <c>SourcesTotal</c> é a soma
/// dos dois. <c>Reserved</c> é o das caixinhas: já saiu das fontes e não está em <c>SourcesTotal</c>.
/// </summary>
public sealed record DashboardAvailability(
    AvailabilityGroup FreeMoney, AvailabilityGroup Benefits, decimal SourcesTotal, decimal Reserved);

/// <summary>Soma dos saldos, inclusive os negativos, e as fontes. A arquivada só aparece se tem saldo.</summary>
public sealed record AvailabilityGroup(decimal Total, IReadOnlyList<AvailableSource> Sources);

public sealed record AvailableSource(Guid Id, string Name, FinancialSourceType Type, bool IsArchived, decimal Balance);

/// <summary>
/// O que falta pagar e receber. Nada daqui é despesa ou receita realizada. <c>TotalPayable</c> soma faturas, parcelas e
/// despesas recorrentes; <c>TotalReceivable</c>, as receitas recorrentes.
/// </summary>
public sealed record DashboardCommitments(
    decimal TotalPayable,
    decimal TotalReceivable,
    CommitmentGroup CardInvoices,
    CommitmentGroup Installments,
    CommitmentGroup RecurringExpenses,
    CommitmentGroup RecurringIncome);

/// <summary>
/// <c>Total</c>, <c>Count</c> e <c>OverdueTotal</c> contam todos os compromissos do grupo. <c>Items</c> traz todos os vencidos e os 10
/// próximos, por data.
/// </summary>
public sealed record CommitmentGroup(decimal Total, int Count, decimal OverdueTotal, IReadOnlyList<Commitment> Items);

/// <summary>
/// Um compromisso. <c>OriginId</c> é o cartão, o parcelamento ou a recorrência; <c>ItemId</c>, a fatura ou a ocorrência
/// (<c>null</c> na parcela, identificada por <c>InstallmentNumber</c>). Na fatura, <c>Amount</c> é o que falta pagar.
/// </summary>
public sealed record Commitment(
    CommitmentOrigin Origin,
    Guid OriginId,
    Guid? ItemId,
    int? InstallmentNumber,
    int? InstallmentCount,
    string Description,
    decimal Amount,
    DateOnly DueDate,
    bool IsOverdue);

public enum CommitmentOrigin
{
    CardInvoice,
    InstallmentPlan,
    RecurringExpense,
    RecurringIncome,
}

/// <summary>Caixinhas ativas, em ordem de nome.</summary>
public sealed record DashboardSavingsBoxes(decimal TotalReserved, int ActiveBoxes, IReadOnlyList<DashboardSavingsBox> Items);

/// <summary><c>Goal</c> só com meta. <c>IsNearGoal</c>: já juntou 80% ou mais, sem ter chegado à meta.</summary>
public sealed record DashboardSavingsBox(
    Guid Id, string Name, decimal Balance, SavingsGoal? Goal, DateOnly? Deadline, bool IsNearGoal);

/// <summary>Os totais de hoje do patrimônio líquido. <c>LatestEvolution</c> é <c>null</c> se nenhum mês foi registrado.</summary>
public sealed record DashboardNetWorth(
    decimal NetWorth, decimal TotalAssets, decimal TotalLiabilities, NetWorthEvolution? LatestEvolution);
