using Microsoft.EntityFrameworkCore;
using PFM.Application.Common.Persistence;
using PFM.Domain.Categories;
using PFM.Domain.Transactions;

namespace PFM.Application.Reports;

/// <summary>Soma de um mês (<see cref="Month"/> = dia 1º), por categoria, tipo e situação.</summary>
internal sealed record CategoryMovement(DateOnly Month, Guid CategoryId, TransactionType Type, TransactionStatus Status, decimal Amount);

internal sealed record CategoryRow(Guid Id, string Name, CategoryKind Kind, Guid? ParentId, bool IsArchived);

/// <summary>
/// O que conta como receita e despesa, num lugar só: o resumo mensal e os relatórios somam por aqui e sempre batem.
/// <para>
/// Três consultas, sem rastreamento e agrupadas no SQL Server: lançamentos (só receita e despesa, sem cancelados; o
/// estorno, com <c>ReversalOfId</c>, entra invertido no mês da própria data), compras no cartão (inteiras, no mês da
/// compra) e estornos de compra (abatem no mês deles). Transferência, ajuste e pagamento de fatura nunca entram. O
/// filtro global de isolamento vale em todas.
/// </para>
/// </summary>
internal static class CategoryMovements
{
    /// <summary>Movimentos com data entre <paramref name="first"/> e <paramref name="last"/>, inclusive.</summary>
    public static async Task<List<CategoryMovement>> LoadAsync(
        IAppDbContext db, DateOnly first, DateOnly last, CancellationToken cancellationToken)
    {
        var transactions = await db.Transactions.AsNoTracking()
            .Where(t => t.Date >= first && t.Date <= last
                && (t.Type == TransactionType.Income || t.Type == TransactionType.Expense)
                && t.Status != TransactionStatus.Canceled
                && t.CategoryId != null)
            .GroupBy(t => new { t.Date.Year, t.Date.Month, CategoryId = t.CategoryId!.Value, t.Type, t.Status })
            .Select(g => new
            {
                g.Key,
                Amount = g.Sum(t => t.ReversalOfId == null ? t.Amount : -t.Amount),
            })
            .ToListAsync(cancellationToken);

        var purchases = await db.CardPurchases.AsNoTracking()
            .Where(p => p.Date >= first && p.Date <= last)
            .GroupBy(p => new { p.Date.Year, p.Date.Month, p.CategoryId })
            .Select(g => new { g.Key, Amount = g.Sum(p => p.TotalAmount) })
            .ToListAsync(cancellationToken);

        var refunds = await db.CardRefunds.AsNoTracking()
            .Where(r => r.Date >= first && r.Date <= last)
            .Join(db.CardPurchases, r => r.PurchaseId, p => p.Id, (r, p) => new { r.Date, p.CategoryId, r.Amount })
            .GroupBy(x => new { x.Date.Year, x.Date.Month, x.CategoryId })
            .Select(g => new { g.Key, Amount = g.Sum(x => x.Amount) })
            .ToListAsync(cancellationToken);

        return
        [
            .. transactions.Select(x => new CategoryMovement(
                new DateOnly(x.Key.Year, x.Key.Month, 1), x.Key.CategoryId, x.Key.Type, x.Key.Status, x.Amount)),
            .. purchases.Select(x => Card(x.Key.Year, x.Key.Month, x.Key.CategoryId, x.Amount)),
            .. refunds.Select(x => Card(x.Key.Year, x.Key.Month, x.Key.CategoryId, -x.Amount)),
        ];
    }

    /// <summary>Categorias visíveis ao usuário (dele e globais), em ordem de nome.</summary>
    public static Task<List<CategoryRow>> CategoriesAsync(IAppDbContext db, CancellationToken cancellationToken) =>
        db.Categories.AsNoTracking()
            .OrderBy(c => c.Name)
            .Select(c => new CategoryRow(c.Id, c.Name, c.Kind, c.ParentId, c.ArchivedAt != null))
            .ToListAsync(cancellationToken);

    private static CategoryMovement Card(int year, int month, Guid categoryId, decimal amount) =>
        new(new DateOnly(year, month, 1), categoryId, TransactionType.Expense, TransactionStatus.Confirmed, amount);
}
