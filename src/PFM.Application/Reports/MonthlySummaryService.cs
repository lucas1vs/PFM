using FluentValidation;
using Microsoft.EntityFrameworkCore;
using PFM.Application.Common.Persistence;
using PFM.Domain.Categories;
using PFM.Domain.Transactions;

namespace PFM.Application.Reports;

/// <summary>
/// Resumo mensal, só leitura: nada é gravado e nenhum saldo é armazenado.
/// <para>
/// Quatro consultas, sem rastreamento: (1) a soma dos lançamentos do mês agrupada no SQL Server por categoria, tipo e
/// situação; (2) e (3) as somas das compras no cartão e dos estornos delas, por categoria; (4) as categorias visíveis ao usuário (dele e globais) para montar a árvore. O filtro global de
/// isolamento vale em todas: lançamentos e categorias de outro usuário nunca entram.
/// </para>
/// <para>
/// Estorno: é um lançamento próprio, confirmado, com o mesmo tipo e categoria do original e <c>ReversalOfId</c>
/// preenchido. Entra com sinal invertido no mês da própria data (mesma regra de <see cref="Transaction.BalanceEffectOn"/>);
/// o original fica no mês dele. Por isso um mês pode ter valor negativo numa categoria, ou no total, quando o
/// estorno é de um lançamento de outro mês.
/// </para>
/// <para>
/// Cartão: a compra é despesa confirmada, inteira, no mês dela (mesmo parcelada); o estorno da compra abate no mês
/// dele. O pagamento da fatura é um <see cref="TransactionType.CardPayment"/> e nunca entra: o gasto já contou.
/// </para>
/// </summary>
public sealed class MonthlySummaryService(IAppDbContext db, IValidator<MonthlySummaryQuery> validator)
{
    public const int MinYear = 1;
    public const int MaxYear = 9999;

    public async Task<MonthlySummaryResponse> GetAsync(MonthlySummaryQuery query, CancellationToken cancellationToken = default)
    {
        await validator.ValidateAndThrowAsync(query, cancellationToken);

        var year = query.Year!.Value;
        var month = query.Month!.Value;
        var first = new DateOnly(year, month, 1);
        var last = new DateOnly(year, month, DateTime.DaysInMonth(year, month));

        var movements = await db.Transactions.AsNoTracking()
            .Where(t => t.Date >= first && t.Date <= last
                && (t.Type == TransactionType.Income || t.Type == TransactionType.Expense)
                && t.Status != TransactionStatus.Canceled
                && t.CategoryId != null)
            .GroupBy(t => new { CategoryId = t.CategoryId!.Value, t.Type, t.Status })
            .Select(g => new Movement(
                g.Key.CategoryId,
                g.Key.Type,
                g.Key.Status,
                g.Sum(t => t.ReversalOfId == null ? t.Amount : -t.Amount)))
            .ToListAsync(cancellationToken);

        movements.AddRange(await db.CardPurchases.AsNoTracking()
            .Where(p => p.Date >= first && p.Date <= last)
            .GroupBy(p => p.CategoryId)
            .Select(g => new Movement(g.Key, TransactionType.Expense, TransactionStatus.Confirmed, g.Sum(p => p.TotalAmount)))
            .ToListAsync(cancellationToken));

        movements.AddRange(await db.CardRefunds.AsNoTracking()
            .Where(r => r.Date >= first && r.Date <= last)
            .Join(db.CardPurchases, r => r.PurchaseId, p => p.Id, (r, p) => new { p.CategoryId, r.Amount })
            .GroupBy(x => x.CategoryId)
            .Select(g => new Movement(g.Key, TransactionType.Expense, TransactionStatus.Confirmed, -g.Sum(x => x.Amount)))
            .ToListAsync(cancellationToken));

        var categories = await db.Categories.AsNoTracking()
            .OrderBy(c => c.Name)
            .Select(c => new CategoryRow(c.Id, c.Name, c.Kind, c.ParentId, c.ArchivedAt != null))
            .ToListAsync(cancellationToken);

        var realizedIncome = Sum(movements, TransactionType.Income, TransactionStatus.Confirmed);
        var realizedExpenses = Sum(movements, TransactionType.Expense, TransactionStatus.Confirmed);

        return new MonthlySummaryResponse(
            new MonthlySummaryPeriod(year, month),
            new RealizedSummary(realizedIncome, realizedExpenses, realizedIncome - realizedExpenses),
            new PendingSummary(
                Sum(movements, TransactionType.Income, TransactionStatus.Pending),
                Sum(movements, TransactionType.Expense, TransactionStatus.Pending)),
            new CategorySummaryGroups(
                Tree(categories, movements, CategoryKind.Income),
                Tree(categories, movements, CategoryKind.Expense)));
    }

    private static decimal Sum(List<Movement> movements, TransactionType type, TransactionStatus status) =>
        movements.Where(m => m.Type == type && m.Status == status).Sum(m => m.Amount);

    /// <summary>
    /// Árvore de um tipo. Aparecem: as categorias ativas (mesmo zeradas), as arquivadas com movimento no mês e,
    /// como nó estrutural, a principal arquivada sem movimento que tem alguma subcategoria a mostrar.
    /// </summary>
    private static List<CategorySummary> Tree(List<CategoryRow> categories, List<Movement> movements, CategoryKind kind)
    {
        var realized = movements.Where(m => m.Status == TransactionStatus.Confirmed)
            .GroupBy(m => m.CategoryId).ToDictionary(g => g.Key, g => g.Sum(m => m.Amount));
        var pending = movements.Where(m => m.Status == TransactionStatus.Pending)
            .GroupBy(m => m.CategoryId).ToDictionary(g => g.Key, g => g.Sum(m => m.Amount));
        var moved = movements.Select(m => m.CategoryId).ToHashSet();
        var childrenOf = categories.Where(c => c.ParentId is not null).ToLookup(c => c.ParentId!.Value);

        CategorySummary? Node(CategoryRow category)
        {
            var children = childrenOf[category.Id].Select(Node).OfType<CategorySummary>().ToList();
            if (category.IsArchived && !moved.Contains(category.Id) && children.Count == 0)
            {
                return null;
            }

            var realizedDirect = realized.GetValueOrDefault(category.Id);
            var pendingDirect = pending.GetValueOrDefault(category.Id);
            return new CategorySummary(
                category.Id,
                category.Name,
                category.ParentId,
                category.IsArchived,
                realizedDirect,
                realizedDirect + children.Sum(c => c.RealizedTotalAmount),
                pendingDirect,
                pendingDirect + children.Sum(c => c.PendingTotalAmount),
                children);
        }

        return categories
            .Where(c => c.Kind == kind && c.ParentId is null)
            .Select(Node)
            .OfType<CategorySummary>()
            .ToList();
    }

    private sealed record Movement(Guid CategoryId, TransactionType Type, TransactionStatus Status, decimal Amount);

    private sealed record CategoryRow(Guid Id, string Name, CategoryKind Kind, Guid? ParentId, bool IsArchived);
}
