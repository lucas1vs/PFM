using FluentValidation;
using PFM.Application.Common;
using PFM.Application.Common.Errors;
using PFM.Application.Common.Persistence;
using PFM.Domain.Categories;
using PFM.Domain.Common;
using PFM.Domain.Transactions;

namespace PFM.Application.Reports;

/// <summary>
/// Relatórios de despesas realizadas, só leitura: evolução mensal com participação e indicadores, e comparação de dois
/// períodos. As somas são as do resumo mensal (<see cref="CategoryMovements"/>): cada mês daqui é igual ao
/// <c>realized.expenses</c> de lá. Previstos não entram.
/// </summary>
public sealed class ExpenseReportService(
    IAppDbContext db,
    TimeProvider timeProvider,
    IValidator<ExpenseHistoryQuery> historyValidator,
    IValidator<ExpenseComparisonQuery> comparisonValidator)
{
    public async Task<ExpenseHistoryResponse> GetHistoryAsync(ExpenseHistoryQuery query, CancellationToken cancellationToken = default)
    {
        await historyValidator.ValidateAndThrowAsync(query, cancellationToken);

        var current = CurrentMonth();
        var (from, to) = query.Months is int count
            ? (current.AddMonths(1 - count), current)
            : (ReportMonths.Parse(query.From!), ReportMonths.Parse(query.To!));

        var categories = await CategoryMovements.CategoriesAsync(db, cancellationToken);
        if (query.CategoryId is Guid categoryId)
        {
            categories = Only(categories, categoryId);
        }

        var ids = categories.Select(c => c.Id).ToHashSet();
        var expenses = (await ExpensesAsync(from, to, cancellationToken)).Where(e => ids.Contains(e.CategoryId)).ToList();
        var months = ReportMonths.Range(from, to);
        var totals = months.Select(month => expenses.Where(e => e.Month == month).Sum(e => e.Amount)).ToList();

        return new ExpenseHistoryResponse(
            ReportMonths.Text(from),
            ReportMonths.Text(to),
            totals.Sum(),
            months.Select((month, i) => new MonthlyExpense(
                ReportMonths.Text(month), month == current, totals[i], i == 0 ? null : Change(totals[i - 1], totals[i]))).ToList(),
            Indicators(months.Zip(totals).Where(x => x.First < current).ToList()),
            History(categories, expenses, months));
    }

    public async Task<ExpenseComparisonResponse> CompareAsync(ExpenseComparisonQuery query, CancellationToken cancellationToken = default)
    {
        await comparisonValidator.ValidateAndThrowAsync(query, cancellationToken);

        var current = CurrentMonth();
        var from = query.From is null ? current : ReportMonths.Parse(query.From);
        var to = query.To is null ? current : ReportMonths.Parse(query.To);
        var baseFrom = query.BaseFrom is null ? from.AddMonths(-ReportMonths.Count(from, to)) : ReportMonths.Parse(query.BaseFrom);
        var baseTo = query.BaseTo is null ? from.AddMonths(-1) : ReportMonths.Parse(query.BaseTo);

        var categories = await CategoryMovements.CategoriesAsync(db, cancellationToken);
        var expenses = await ExpensesAsync(from, to, cancellationToken);
        var baseExpenses = await ExpensesAsync(baseFrom, baseTo, cancellationToken);

        var period = Period(from, to, current, expenses);
        var basePeriod = Period(baseFrom, baseTo, current, baseExpenses);
        var compared = Compare(categories, expenses, baseExpenses);

        return new ExpenseComparisonResponse(
            period,
            basePeriod,
            period.Months == basePeriod.Months && period.IsPartial == basePeriod.IsPartial,
            Change(basePeriod.Total, period.Total),
            Change(basePeriod.MonthlyAverage, period.MonthlyAverage),
            Largest(compared.Where(c => c.Change.Amount > 0m).OrderByDescending(c => c.Change.Amount)),
            Largest(compared.Where(c => c.Change.Amount < 0m).OrderBy(c => c.Change.Amount)),
            compared);
    }

    // ---------- Cálculos ----------

    internal static ExpenseChange Change(decimal before, decimal after) =>
        new(after - before, before > 0m ? Percent(after - before, before) : null);

    internal static ExpenseIndicators Indicators(IReadOnlyList<(DateOnly Month, decimal Amount)> completed)
    {
        if (completed.Count == 0)
        {
            return new ExpenseIndicators(0, 0, null, null, null, null);
        }

        // OrderBy é estável e os meses já vêm em ordem: no empate, fica o mais antigo.
        var highest = completed.OrderByDescending(m => m.Amount).First();
        var lowest = completed.OrderBy(m => m.Amount).First();
        return new ExpenseIndicators(
            completed.Count,
            completed.Count(m => m.Amount != 0m),
            Average(completed.Sum(m => m.Amount), completed.Count),
            new MonthAmount(ReportMonths.Text(highest.Month), highest.Amount),
            new MonthAmount(ReportMonths.Text(lowest.Month), lowest.Amount),
            Trend(completed.Select(m => m.Amount).ToList()));
    }

    private static ExpenseTrend? Trend(List<decimal> amounts)
    {
        var half = amounts.Count / 2;
        if (half == 0)
        {
            return null;
        }

        var first = amounts.Take(half).Sum();
        var second = amounts.TakeLast(half).Sum();
        var direction = second > first ? TrendDirection.Increase
            : second < first ? TrendDirection.Decrease
            : TrendDirection.Stable;
        return new ExpenseTrend(direction, Average(first, half), Average(second, half));
    }

    private static decimal Average(decimal total, int count) => Round(total / count);

    private static decimal Percent(decimal part, decimal whole) => Round(part / whole * 100m);

    private static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    private static decimal? Share(decimal amount, decimal whole) => amount > 0m && whole > 0m ? Percent(amount, whole) : null;

    private static CategoryChange? Largest(IEnumerable<CategoryExpenseComparison> ordered) =>
        ordered.Select(c => new CategoryChange(c.CategoryId, c.Name, c.Change)).FirstOrDefault();

    private static ComparedPeriod Period(DateOnly from, DateOnly to, DateOnly current, List<CategoryMovement> expenses)
    {
        var months = ReportMonths.Count(from, to);
        var total = expenses.Sum(e => e.Amount);
        return new ComparedPeriod(ReportMonths.Text(from), ReportMonths.Text(to), months, to == current, total, Average(total, months));
    }

    // ---------- Categorias ----------

    /// <summary>
    /// Aparecem as categorias ativas (mesmo zeradas) e as arquivadas com movimento, ou com subcategoria a mostrar: a
    /// mesma regra do resumo mensal.
    /// </summary>
    private static List<T> Tree<T>(List<CategoryRow> categories, HashSet<Guid> moved, Func<CategoryRow, List<T>, T> node)
    {
        var ids = categories.Select(c => c.Id).ToHashSet();
        var childrenOf = categories.Where(c => c.ParentId is not null).ToLookup(c => c.ParentId!.Value);

        List<T> Nodes(IEnumerable<CategoryRow> rows) => rows
            .Select(row => (Row: row, Children: Nodes(childrenOf[row.Id])))
            .Where(x => !x.Row.IsArchived || moved.Contains(x.Row.Id) || x.Children.Count > 0)
            .Select(x => node(x.Row, x.Children))
            .ToList();

        // Raiz: categoria principal, ou a subcategoria pedida no filtro (sem a principal dela).
        return Nodes(categories.Where(c => c.Kind == CategoryKind.Expense && (c.ParentId is not Guid parent || !ids.Contains(parent))));
    }

    private static List<CategoryExpenseHistory> History(List<CategoryRow> categories, List<CategoryMovement> expenses, List<DateOnly> months)
    {
        var direct = expenses.GroupBy(e => (e.CategoryId, e.Month)).ToDictionary(g => g.Key, g => g.Sum(e => e.Amount));

        var roots = Tree<HistoryNode>(categories, Moved(expenses), (row, children) =>
        {
            var own = months.Select(month => direct.GetValueOrDefault((row.Id, month))).ToList();
            return new HistoryNode(row, own.Sum(), own.Select((amount, i) => amount + children.Sum(c => c.Amounts[i])).ToList(), children);
        });

        // Participação: sobre o que as principais gastaram de fato; as que só têm estorno não entram na conta.
        var whole = roots.Sum(r => Math.Max(0m, r.Amounts.Sum()));
        var wholeByMonth = months.Select((_, i) => roots.Sum(r => Math.Max(0m, r.Amounts[i]))).ToList();

        CategoryExpenseHistory Response(HistoryNode node) => new(
            node.Row.Id, node.Row.Name, node.Row.ParentId, node.Row.IsArchived,
            node.Amounts.Sum(), node.Direct, Share(node.Amounts.Sum(), whole),
            months.Select((month, i) => new CategoryMonthlyExpense(
                ReportMonths.Text(month), node.Amounts[i], Share(node.Amounts[i], wholeByMonth[i]))).ToList(),
            node.Children.Select(Response).ToList());

        return roots.Select(Response).ToList();
    }

    private static List<CategoryExpenseComparison> Compare(
        List<CategoryRow> categories, List<CategoryMovement> expenses, List<CategoryMovement> baseExpenses)
    {
        var after = expenses.GroupBy(e => e.CategoryId).ToDictionary(g => g.Key, g => g.Sum(e => e.Amount));
        var before = baseExpenses.GroupBy(e => e.CategoryId).ToDictionary(g => g.Key, g => g.Sum(e => e.Amount));

        return Tree<CategoryExpenseComparison>(categories, Moved(expenses.Concat(baseExpenses)), (row, children) =>
        {
            var baseAmount = before.GetValueOrDefault(row.Id) + children.Sum(c => c.BaseAmount);
            var amount = after.GetValueOrDefault(row.Id) + children.Sum(c => c.Amount);
            return new CategoryExpenseComparison(
                row.Id, row.Name, row.ParentId, row.IsArchived, baseAmount, amount, Change(baseAmount, amount), children);
        });
    }

    private static HashSet<Guid> Moved(IEnumerable<CategoryMovement> expenses) => expenses.Select(e => e.CategoryId).ToHashSet();

    /// <summary>A categoria pedida e as subcategorias dela. A de outro usuário não aparece na lista: 404.</summary>
    private static List<CategoryRow> Only(List<CategoryRow> categories, Guid id)
    {
        var category = categories.SingleOrDefault(c => c.Id == id) ?? throw new NotFoundException("Categoria não encontrada.");
        return category.Kind == CategoryKind.Expense
            ? categories.Where(c => c.Id == id || c.ParentId == id).ToList()
            : throw new DomainException("O relatório de despesas exige uma categoria de despesa.");
    }

    // ---------- Apoio ----------

    private async Task<List<CategoryMovement>> ExpensesAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken) =>
        (await CategoryMovements.LoadAsync(db, from, ReportMonths.LastDay(to), cancellationToken))
            .Where(m => m.Type == TransactionType.Expense && m.Status == TransactionStatus.Confirmed)
            .ToList();

    private DateOnly CurrentMonth() => ReportMonths.Of(BrasiliaTime.Today(timeProvider));

    private sealed record HistoryNode(CategoryRow Row, decimal Direct, List<decimal> Amounts, List<HistoryNode> Children);
}
