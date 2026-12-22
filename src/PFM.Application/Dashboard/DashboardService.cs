using FluentValidation;
using Microsoft.EntityFrameworkCore;
using PFM.Application.Budgets;
using PFM.Application.Common;
using PFM.Application.Common.Persistence;
using PFM.Application.CreditCards;
using PFM.Application.FinancialSources;
using PFM.Application.InstallmentPlans;
using PFM.Application.Reports;
using PFM.Application.SavingsBoxes;
using PFM.Domain.Accounts;
using PFM.Domain.Transactions;

namespace PFM.Application.Dashboard;

/// <summary>
/// Visão consolidada, só leitura. Coordena os serviços que já existem: cada valor é o que a rota do módulo devolve, e
/// nenhuma regra financeira é refeita aqui. Dados de outro usuário ficam de fora pelo filtro global.
/// </summary>
public sealed class DashboardService(
    IAppDbContext db,
    MonthlySummaryService monthlySummary,
    BudgetService budgets,
    FinancialSourceService sources,
    SavingsBoxService savingsBoxes,
    InstallmentPlanService installmentPlans,
    NetWorthService netWorth,
    TimeProvider timeProvider,
    IValidator<DashboardOverviewQuery> validator)
{
    /// <summary>A partir de quanto da meta (%) a caixinha está perto dela.</summary>
    public const decimal NearGoalPercent = 80m;

    /// <summary>
    /// Tudo é lido como um instante só: sem isso, um pagamento feito entre duas consultas apareceria no saldo e não nos
    /// compromissos, ou o contrário.
    /// </summary>
    public async Task<DashboardOverviewResponse> GetOverviewAsync(DashboardOverviewQuery query, CancellationToken cancellationToken = default)
    {
        await validator.ValidateAndThrowAsync(query, cancellationToken);

        var today = BrasiliaTime.Today(timeProvider);
        var month = query.Year is int year ? new DateOnly(year, query.Month!.Value, 1) : ReportMonths.Of(today);
        return await db.ReadConsistentlyAsync(async token => new DashboardOverviewResponse(
            await PeriodAsync(month, today, token),
            await CurrentAsync(today, token)), cancellationToken);
    }

    // ---------- Mês pedido ----------

    private async Task<DashboardPeriod> PeriodAsync(DateOnly month, DateOnly today, CancellationToken cancellationToken)
    {
        var previousMonth = month.AddMonths(-1);
        var summary = await monthlySummary.GetAsync(new MonthlySummaryQuery(month.Year, month.Month), cancellationToken);
        var previous = (await monthlySummary.GetAsync(new MonthlySummaryQuery(previousMonth.Year, previousMonth.Month), cancellationToken)).Realized;
        var budget = await budgets.GetOrDefaultAsync(ReportMonths.Text(month), cancellationToken);

        var realized = summary.Realized;
        return new DashboardPeriod(
            ReportMonths.Text(month),
            month >= ReportMonths.Of(today),
            new DashboardSummary(realized, summary.Pending, new DashboardComparison(
                ReportMonths.Text(previousMonth),
                previous,
                ExpenseReportService.Change(previous.Income, realized.Income),
                ExpenseReportService.Change(previous.Expenses, realized.Expenses),
                ExpenseReportService.Change(previous.Result, realized.Result))),
            budget is null ? null : Budget(budget));
    }

    private static DashboardBudget Budget(BudgetResponse budget) => new(
        budget.IsClosed, budget.Totals.Planned, budget.Totals.Realized, budget.Totals.RealizedWithoutBudget,
        budget.Items.Select(i => new DashboardBudgetItem(
            i.CategoryId, i.Name, i.ParentCategoryId, i.Percent, i.FixedAmount, i.Limit, i.Realized, i.ConsumedPercent, i.Remaining, i.Status)).ToList());

    // ---------- Situação de hoje ----------

    private async Task<DashboardCurrent> CurrentAsync(DateOnly today, CancellationToken cancellationToken)
    {
        var accounts = await sources.ListAsync(includeArchived: true, cancellationToken);
        var boxes = SavingsBoxes(await savingsBoxes.ListAsync(includeClosed: false, cancellationToken));
        var commitments = await CommitmentsAsync(today, cancellationToken);
        var worth = await netWorth.GetAsync(cancellationToken);
        var evolution = await netWorth.LatestEvolutionAsync(cancellationToken);

        return new DashboardCurrent(
            today,
            Availability(accounts, boxes.TotalReserved),
            commitments,
            boxes,
            new DashboardNetWorth(worth.NetWorth, worth.Assets.Total, worth.Liabilities.Total, evolution));
    }

    internal static DashboardAvailability Availability(IReadOnlyList<FinancialSourceResponse> sources, decimal reserved)
    {
        var groups = sources.ToLookup(s => FinancialSourceTypes.Benefits.Contains(s.Type));
        return new DashboardAvailability(Group(groups[false]), Group(groups[true]), sources.Sum(s => s.Balance), reserved);

        static AvailabilityGroup Group(IEnumerable<FinancialSourceResponse> group)
        {
            var shown = group.Where(s => !s.IsArchived || s.Balance != 0m)
                .Select(s => new AvailableSource(s.Id, s.Name, s.Type, s.IsArchived, s.Balance)).ToList();
            return new AvailabilityGroup(shown.Sum(s => s.Balance), shown);
        }
    }

    internal static DashboardSavingsBoxes SavingsBoxes(IReadOnlyList<SavingsBoxResponse> boxes) => new(
        boxes.Sum(b => b.Balance),
        boxes.Count,
        boxes.Select(b => new DashboardSavingsBox(
            b.Id, b.Name, b.Balance, b.Goal, b.Deadline, b.Goal is { IsReached: false, Percent: >= NearGoalPercent })).ToList());

    // ---------- Compromissos ----------

    private async Task<DashboardCommitments> CommitmentsAsync(DateOnly today, CancellationToken cancellationToken)
    {
        var invoices = Group(await CardInvoicesAsync(today, cancellationToken));
        var installments = Installments(await installmentPlans.SummaryAsync(month: null, cancellationToken));
        var recurring = (await RecurringAsync(today, cancellationToken)).ToLookup(c => c.Origin);
        var expenses = Group(recurring[CommitmentOrigin.RecurringExpense]);
        var income = Group(recurring[CommitmentOrigin.RecurringIncome]);

        return new DashboardCommitments(
            invoices.Total + installments.Total + expenses.Total, income.Total, invoices, installments, expenses, income);
    }

    /// <summary>
    /// Faturas com valor a pagar, de todos os cartões: vencidas, fechadas, a do ciclo atual e as futuras. As parcelas da
    /// compra aparecem só dentro delas. A do ciclo atual que ainda não foi gravada não tem movimento, então nada falta aqui.
    /// </summary>
    private async Task<List<Commitment>> CardInvoicesAsync(DateOnly today, CancellationToken cancellationToken)
    {
        var invoices = await db.CardInvoices.AsNoTracking().ToListAsync(cancellationToken);
        var statements = await CardStatements.ComputeAsync(db, cardId: null, invoices, cancellationToken);
        var names = await db.CreditCards.AsNoTracking().Select(c => new { c.Id, c.Name }).ToDictionaryAsync(c => c.Id, c => c.Name, cancellationToken);

        return statements.Values.SelectMany(s => s.Invoices)
            .Where(i => i.Remaining > 0m)
            .Select(i => new Commitment(CommitmentOrigin.CardInvoice, i.Invoice.CardId, i.Invoice.Id, null, null,
                names[i.Invoice.CardId], i.Remaining, i.Invoice.DueDate, i.Invoice.DueDate < today))
            .ToList();
    }

    private static CommitmentGroup Installments(InstallmentSummaryResponse summary)
    {
        return new CommitmentGroup(summary.Remaining, summary.OpenInstallments, summary.OverdueAmount,
            [.. summary.Overdue.Select(i => Item(i, isOverdue: true)), .. summary.Upcoming.Select(i => Item(i, isOverdue: false))]);

        static Commitment Item(DueInstallment i, bool isOverdue) => new(CommitmentOrigin.InstallmentPlan, i.PlanId, null,
            i.Number, i.InstallmentCount, i.Description, i.Amount, i.DueDate, isOverdue);
    }

    /// <summary>
    /// Receitas e despesas previstas geradas por recorrência. Confirmada, cancelada ou ignorada não é mais prevista e sai. O
    /// depósito recorrente em caixinha é transferência, e não entra. Sem descrição, vale o nome da categoria.
    /// </summary>
    private async Task<List<Commitment>> RecurringAsync(DateOnly today, CancellationToken cancellationToken)
    {
        var rows = await db.RecurrenceOccurrences.AsNoTracking()
            .Join(db.Transactions, o => o.TransactionId, t => t.Id, (o, t) => new { o, t })
            .Where(x => x.t.Status == TransactionStatus.Pending
                && (x.t.Type == TransactionType.Income || x.t.Type == TransactionType.Expense))
            .Join(db.Categories, x => x.t.CategoryId, c => c.Id, (x, c) => new
            {
                x.o.RecurrenceId, OccurrenceId = x.o.Id, x.t.Type, x.t.Description, Category = c.Name, x.t.Amount, x.t.Date,
            })
            .ToListAsync(cancellationToken);

        return rows.Select(r => new Commitment(
            r.Type == TransactionType.Income ? CommitmentOrigin.RecurringIncome : CommitmentOrigin.RecurringExpense,
            r.RecurrenceId, r.OccurrenceId, null, null, r.Description ?? r.Category, r.Amount, r.Date, r.Date < today)).ToList();
    }

    /// <summary>Os totais são de todos; a lista segue o limite do resumo dos parcelamentos.</summary>
    internal static CommitmentGroup Group(IEnumerable<Commitment> commitments)
    {
        var all = commitments.OrderBy(c => c.DueDate).ThenBy(c => c.Description, StringComparer.CurrentCulture).ToList();
        var overdue = all.Where(c => c.IsOverdue).ToList();
        return new CommitmentGroup(all.Sum(c => c.Amount), all.Count, overdue.Sum(c => c.Amount),
            [.. overdue, .. all.Where(c => !c.IsOverdue).Take(InstallmentPlanService.UpcomingCount)]);
    }
}
