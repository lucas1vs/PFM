using FluentValidation;
using Microsoft.EntityFrameworkCore;
using PFM.Application.Common;
using PFM.Application.Common.Errors;
using PFM.Application.Common.Persistence;
using PFM.Application.InstallmentPlans;
using PFM.Application.Reports;
using PFM.Domain.Accounts;
using PFM.Domain.Budgets;
using PFM.Domain.Categories;
using PFM.Domain.Common;
using PFM.Domain.Transactions;

namespace PFM.Application.Budgets;

/// <summary>
/// Orçamento mensal por categoria. O realizado vem das mesmas somas do resumo mensal (<see cref="CategoryMovements"/>):
/// compra no cartão conta no mês dela, estorno no mês dele, e transferência, ajuste e pagamento de fatura não contam.
/// Consultar nunca grava nada.
/// </summary>
public sealed class BudgetService(
    IAppDbContext db,
    ICurrentUser currentUser,
    TimeProvider timeProvider,
    IValidator<SetBudgetRequest> setValidator)
{
    /// <summary>Até quantos meses à frente dá para planejar.</summary>
    public const int MaxMonthsAhead = 12;

    public async Task<BudgetResponse> GetAsync(string month, CancellationToken cancellationToken = default)
    {
        var budget = await FindAsync(ReportMonths.ParseOrThrow(month), tracking: false, cancellationToken);
        return await ResponseAsync(budget, cancellationToken);
    }

    /// <summary>Como <see cref="GetAsync"/>, mas <c>null</c> se o mês não tem orçamento.</summary>
    public async Task<BudgetResponse?> GetOrDefaultAsync(string month, CancellationToken cancellationToken = default)
    {
        var reference = ReportMonths.ParseOrThrow(month);
        var budget = await db.Budgets.AsNoTracking().SingleOrDefaultAsync(b => b.Month == reference, cancellationToken);
        return budget is null ? null : await ResponseAsync(budget, cancellationToken);
    }

    /// <summary>Todos os fechamentos do mês, do mais recente para o mais antigo, com o que cada um congelou.</summary>
    public async Task<IReadOnlyList<BudgetClosureResponse>> ClosuresAsync(string month, CancellationToken cancellationToken = default)
    {
        var budget = await FindAsync(ReportMonths.ParseOrThrow(month), tracking: false, cancellationToken);
        var closures = await db.BudgetClosures.AsNoTracking()
            .Where(c => c.BudgetId == budget.Id)
            .OrderByDescending(c => c.CreatedAt)
            .ToListAsync(cancellationToken);
        var ids = closures.Select(c => c.Id).ToList();
        var items = (await db.BudgetClosureItems.AsNoTracking()
            .Where(i => ids.Contains(i.ClosureId))
            .Join(db.Categories, i => i.CategoryId, c => c.Id, (i, c) => new { Item = i, c.Name })
            .OrderBy(x => x.Name)
            .ToListAsync(cancellationToken)).ToLookup(x => x.Item.ClosureId);

        return closures.Select(c => new BudgetClosureResponse(c.CreatedAt, c.ReopenedAt, c.Income,
            items[c.Id].Select(x => new BudgetClosureItemResponse(
                x.Item.CategoryId, x.Name, x.Item.Percent, x.Item.FixedAmount, x.Item.Limit)).ToList())).ToList();
    }

    /// <summary>Cria o orçamento do mês ou troca a distribuição inteira dele.</summary>
    public async Task<BudgetResponse> SetAsync(string month, SetBudgetRequest request, CancellationToken cancellationToken = default)
    {
        var reference = ReportMonths.ParseOrThrow(month);
        await setValidator.ValidateAndThrowAsync(request, cancellationToken);

        var budget = await db.Budgets.SingleOrDefaultAsync(b => b.Month == reference, cancellationToken) ?? Create(reference);
        var limits = request.Items!.Select(i => (CategoryId: i.CategoryId!.Value, i.Percent, i.Amount)).ToList();
        await ReplaceAsync(budget, limits, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return await ResponseAsync(budget, cancellationToken);
    }

    /// <summary>Cria o orçamento do mês com os limites de outro. É sempre uma ação do usuário: nada se repete sozinho.</summary>
    public async Task<CopyBudgetResponse> CopyAsync(string month, CopyBudgetRequest request, CancellationToken cancellationToken = default)
    {
        var reference = ReportMonths.ParseOrThrow(month);
        var from = request.From is null ? reference.AddMonths(-1) : ReportMonths.ParseOrThrow(request.From);
        var source = await FindAsync(from, tracking: false, cancellationToken);
        if (await db.Budgets.AnyAsync(b => b.Month == reference, cancellationToken))
        {
            throw new DomainException("O mês já tem orçamento. Altere os limites dele.");
        }

        var items = await db.BudgetItems.AsNoTracking().Where(i => i.BudgetId == source.Id).ToListAsync(cancellationToken);
        var categories = await CategoriesAsync(items.Select(i => i.CategoryId), cancellationToken);
        var usable = items.ToLookup(i => categories[i.CategoryId].Category.IsUsableForNewEntries(categories[i.CategoryId].Parent));

        var budget = Create(reference);
        await ReplaceAsync(budget, usable[true].Select(i => (i.CategoryId, i.Percent, i.FixedAmount)).ToList(), cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return new CopyBudgetResponse(
            await ResponseAsync(budget, cancellationToken),
            usable[false].Select(i => categories[i.CategoryId].Category.Name).Order(StringComparer.CurrentCulture).ToList());
    }

    /// <summary>Preserva a renda confirmada até agora: mudanças posteriores não alteram os limites do mês.</summary>
    public async Task<BudgetResponse> FixIncomeAsync(string month, CancellationToken cancellationToken = default)
    {
        var budget = await FindAsync(ReportMonths.ParseOrThrow(month), tracking: true, cancellationToken);
        budget.FixIncome(Confirmed(await IncomeAsync(budget.Month, cancellationToken)), timeProvider.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
        return await ResponseAsync(budget, cancellationToken);
    }

    public async Task<BudgetResponse> ReleaseIncomeAsync(string month, CancellationToken cancellationToken = default)
    {
        var budget = await FindAsync(ReportMonths.ParseOrThrow(month), tracking: true, cancellationToken);
        budget.ReleaseIncome();
        await db.SaveChangesAsync(cancellationToken);
        return await ResponseAsync(budget, cancellationToken);
    }

    /// <summary>Congela a renda considerada e os limites do mês, num registro próprio.</summary>
    public async Task<BudgetResponse> CloseAsync(string month, CancellationToken cancellationToken = default)
    {
        var budget = await FindAsync(ReportMonths.ParseOrThrow(month), tracking: true, cancellationToken);
        var items = await db.BudgetItems.AsNoTracking().Where(i => i.BudgetId == budget.Id).ToListAsync(cancellationToken);
        var income = budget.FixedIncome ?? Confirmed(await IncomeAsync(budget.Month, cancellationToken));

        var (closure, frozen) = budget.Close(items, income, BrasiliaTime.Today(timeProvider), timeProvider.GetUtcNow());
        db.BudgetClosures.Add(closure);
        db.BudgetClosureItems.AddRange(frozen);
        await db.SaveChangesAsync(cancellationToken);
        return await ResponseAsync(budget, cancellationToken);
    }

    /// <summary>Volta a acompanhar os lançamentos e aceitar alterações. O fechamento desfeito fica no histórico.</summary>
    public async Task<BudgetResponse> ReopenAsync(string month, CancellationToken cancellationToken = default)
    {
        var budget = await FindAsync(ReportMonths.ParseOrThrow(month), tracking: true, cancellationToken);
        var closure = await db.BudgetClosures.SingleOrDefaultAsync(c => c.BudgetId == budget.Id && c.ReopenedAt == null, cancellationToken)
            ?? throw new DomainException("O orçamento do mês não está fechado.");
        budget.Reopen(closure, timeProvider.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
        return await ResponseAsync(budget, cancellationToken);
    }

    // ---------- Apoio ----------

    private async Task<Budget> FindAsync(DateOnly month, bool tracking, CancellationToken cancellationToken) =>
        await (tracking ? db.Budgets : db.Budgets.AsNoTracking()).SingleOrDefaultAsync(b => b.Month == month, cancellationToken)
        ?? throw new NotFoundException($"Não há orçamento em {ReportMonths.Text(month)}.");

    private Budget Create(DateOnly month)
    {
        if (month > ReportMonths.Of(BrasiliaTime.Today(timeProvider)).AddMonths(MaxMonthsAhead))
        {
            throw new DomainException($"O orçamento pode ser planejado com até {MaxMonthsAhead} meses de antecedência.");
        }

        var userId = currentUser.UserId ?? throw new InvalidOperationException("Orçamento sem usuário autenticado.");
        var budget = new Budget(userId, month, timeProvider.GetUtcNow());
        db.Budgets.Add(budget);
        return budget;
    }

    private async Task ReplaceAsync(
        Budget budget, List<(Guid CategoryId, decimal? Percent, decimal? Amount)> limits, CancellationToken cancellationToken)
    {
        var current = await db.BudgetItems.Where(i => i.BudgetId == budget.Id).ToListAsync(cancellationToken);
        var categories = await CategoriesAsync(limits.Select(l => l.CategoryId), cancellationToken);
        var items = budget.SetLimits(
            limits.Select(l => new BudgetLimit(categories[l.CategoryId].Category, categories[l.CategoryId].Parent, l.Percent, l.Amount)).ToList(),
            current, timeProvider.GetUtcNow());
        db.BudgetItems.RemoveRange(current);
        db.BudgetItems.AddRange(items);
    }

    /// <summary>As categorias pedidas, com a principal de cada uma, numa consulta só. A de outro usuário não aparece: 404.</summary>
    private async Task<Dictionary<Guid, (Category Category, Category? Parent)>> CategoriesAsync(IEnumerable<Guid> ids, CancellationToken cancellationToken)
    {
        var requested = ids.ToHashSet();
        var loaded = await db.Categories.AsNoTracking()
            .Where(c => requested.Contains(c.Id) || db.Categories.Any(sub => requested.Contains(sub.Id) && sub.ParentId == c.Id))
            .ToDictionaryAsync(c => c.Id, cancellationToken);
        return requested.ToDictionary(id => id, id =>
        {
            var category = loaded.GetValueOrDefault(id) ?? throw new NotFoundException("Categoria não encontrada.");
            return (category, category.ParentId is Guid parentId ? loaded[parentId] : null);
        });
    }

    /// <summary>Receitas confirmadas no mês por fonte. Transferência e ajuste não são receita; o estorno abate no mês dele.</summary>
    private async Task<List<BudgetIncomeSource>> IncomeAsync(DateOnly month, CancellationToken cancellationToken)
    {
        var last = ReportMonths.LastDay(month);
        var rows = await db.Transactions.AsNoTracking()
            .Where(t => t.Date >= month && t.Date <= last && t.Type == TransactionType.Income && t.Status == TransactionStatus.Confirmed)
            .GroupBy(t => t.SourceId)
            .Select(g => new { SourceId = g.Key, Amount = g.Sum(t => t.ReversalOfId == null ? t.Amount : -t.Amount) })
            .Join(db.FinancialSources, x => x.SourceId, s => s.Id, (x, s) => new { s.Id, s.Name, s.Type, x.Amount })
            .OrderBy(x => x.Name)
            .ToListAsync(cancellationToken);
        return rows.Select(r => new BudgetIncomeSource(r.Id, r.Name, r.Type, FinancialSourceTypes.Benefits.Contains(r.Type), r.Amount)).ToList();
    }

    private static decimal Confirmed(List<BudgetIncomeSource> sources) => sources.Where(s => !s.IsBenefit).Sum(s => s.Amount);

    private async Task<BudgetResponse> ResponseAsync(Budget budget, CancellationToken cancellationToken)
    {
        var month = budget.Month;
        var last = ReportMonths.LastDay(month);
        var sources = await IncomeAsync(month, cancellationToken);
        var confirmed = Confirmed(sources);

        decimal income;
        List<Line> lines;
        if (budget.IsClosed)
        {
            var closure = await db.BudgetClosures.AsNoTracking().SingleAsync(c => c.BudgetId == budget.Id && c.ReopenedAt == null, cancellationToken);
            income = closure.Income;
            lines = await db.BudgetClosureItems.AsNoTracking().Where(i => i.ClosureId == closure.Id)
                .Select(i => new Line(i.CategoryId, i.Percent, i.FixedAmount, i.Limit)).ToListAsync(cancellationToken);
        }
        else
        {
            income = budget.FixedIncome ?? confirmed;
            lines = (await db.BudgetItems.AsNoTracking().Where(i => i.BudgetId == budget.Id).ToListAsync(cancellationToken))
                .Select(i => new Line(i.CategoryId, i.Percent, i.FixedAmount, i.LimitFor(income))).ToList();
        }

        var categories = await CategoryMovements.CategoriesAsync(db, cancellationToken);
        var expenses = (await CategoryMovements.LoadAsync(db, month, last, cancellationToken)).Where(m => m.Type == TransactionType.Expense).ToList();
        var realized = Amounts(expenses.Where(m => m.Status == TransactionStatus.Confirmed).Select(m => (m.CategoryId, m.Amount)));
        var pending = Amounts(expenses.Where(m => m.Status == TransactionStatus.Pending).Select(m => (m.CategoryId, m.Amount)));
        var benefits = await BenefitExpensesAsync(month, last, cancellationToken);
        var installments = Amounts((await PlanStatements.LoadAsync(db, planId: null, tracking: false, cancellationToken))
            .SelectMany(s => s.Open.Where(i => i.DueDate >= month && i.DueDate <= last).Select(i => (s.Plan.CategoryId, i.Amount))));

        var byId = lines.ToDictionary(l => l.CategoryId);
        var items = categories.Where(c => byId.ContainsKey(c.Id)).Select(c =>
        {
            var line = byId[c.Id];
            var family = categories.Where(x => x.Id == c.Id || x.ParentId == c.Id).Select(x => x.Id).ToList();
            decimal Sum(Dictionary<Guid, decimal> amounts) => family.Sum(id => amounts.GetValueOrDefault(id));

            var usage = BudgetUsage.Of(line.Limit, Sum(realized), withoutIncome: line.Percent is not null && income <= 0m);
            return new BudgetItemResponse(c.Id, c.Name, c.ParentId, line.Percent, line.FixedAmount, usage.Limit, usage.Realized,
                Sum(benefits), usage.Remaining, usage.ConsumedPercent, usage.Status, Sum(pending), Sum(installments));
        }).ToList();

        var allocated = lines.Sum(l => l.Percent ?? 0m);
        var covered = items.Sum(i => i.Realized);
        return new BudgetResponse(
            ReportMonths.Text(month),
            budget.IsClosed,
            budget.ClosedAt,
            new BudgetIncome(income, budget.IsClosed || budget.FixedIncome is not null, budget.ClosedAt ?? budget.IncomeFixedAt, confirmed,
                sources.Where(s => s.IsBenefit).Sum(s => s.Amount), sources),
            new BudgetTotals(allocated, 100m - allocated, items.Sum(i => i.Limit), covered, realized.Values.Sum() - covered),
            items);
    }

    /// <summary>A parte das despesas confirmadas paga com VR, VA ou VT, por categoria.</summary>
    private Task<Dictionary<Guid, decimal>> BenefitExpensesAsync(DateOnly first, DateOnly last, CancellationToken cancellationToken)
    {
        var types = FinancialSourceTypes.Benefits;
        return db.Transactions.AsNoTracking()
            .Where(t => t.Date >= first && t.Date <= last && t.Type == TransactionType.Expense && t.Status == TransactionStatus.Confirmed
                && db.FinancialSources.Any(s => s.Id == t.SourceId && types.Contains(s.Type)))
            .GroupBy(t => t.CategoryId!.Value)
            .Select(g => new { g.Key, Amount = g.Sum(t => t.ReversalOfId == null ? t.Amount : -t.Amount) })
            .ToDictionaryAsync(x => x.Key, x => x.Amount, cancellationToken);
    }

    private static Dictionary<Guid, decimal> Amounts(IEnumerable<(Guid CategoryId, decimal Amount)> rows) =>
        rows.GroupBy(r => r.CategoryId).ToDictionary(g => g.Key, g => g.Sum(r => r.Amount));

    private sealed record Line(Guid CategoryId, decimal? Percent, decimal? FixedAmount, decimal Limit);
}
