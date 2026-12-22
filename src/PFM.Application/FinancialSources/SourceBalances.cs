using Microsoft.EntityFrameworkCore;
using PFM.Application.Common.Persistence;
using PFM.Domain.Transactions;

namespace PFM.Application.FinancialSources;

/// <summary>
/// Saldo das fontes, somado no banco (o saldo não é armazenado). Mesma regra de
/// <see cref="Transaction.BalanceEffectOn"/>: só confirmados; receita e ajuste somam na origem; despesa,
/// transferência e pagamento de fatura subtraem na origem; transferência soma no destino; o estorno (<c>ReversalOfId</c>) inverte o sinal.
/// Lançamentos de outro usuário ficam de fora pelo filtro global.
/// </summary>
internal static class SourceBalances
{
    /// <summary>Saldo de cada fonte com lançamento até <paramref name="until"/> (inclusive; sem data, todos). Fonte sem lançamento não aparece: saldo 0.</summary>
    public static async Task<Dictionary<Guid, decimal>> ComputeAsync(
        IAppDbContext db, Guid? sourceId, DateOnly? until, CancellationToken cancellationToken)
    {
        var confirmed = db.Transactions.AsNoTracking().Where(t => t.Status == TransactionStatus.Confirmed);
        if (until is DateOnly date)
        {
            confirmed = confirmed.Where(t => t.Date <= date);
        }

        var asOrigin = confirmed.Where(t => sourceId == null || t.SourceId == sourceId)
            .GroupBy(t => t.SourceId)
            .Select(g => new
            {
                SourceId = g.Key,
                Total = g.Sum(t => t.Type == TransactionType.Income || t.Type == TransactionType.Adjustment
                    ? (t.ReversalOfId == null ? t.Amount : -t.Amount)
                    : (t.ReversalOfId == null ? -t.Amount : t.Amount)),
            });

        var asDestination = confirmed
            .Where(t => t.Type == TransactionType.Transfer && t.DestinationSourceId != null
                && (sourceId == null || t.DestinationSourceId == sourceId))
            .GroupBy(t => t.DestinationSourceId!.Value)
            .Select(g => new
            {
                SourceId = g.Key,
                Total = g.Sum(t => t.ReversalOfId == null ? t.Amount : -t.Amount),
            });

        var balances = await asOrigin.ToDictionaryAsync(x => x.SourceId, x => x.Total, cancellationToken);
        foreach (var incoming in await asDestination.ToListAsync(cancellationToken))
        {
            balances[incoming.SourceId] = balances.GetValueOrDefault(incoming.SourceId) + incoming.Total;
        }

        return balances;
    }

    public static async Task<decimal> OfAsync(IAppDbContext db, Guid sourceId, DateOnly? until, CancellationToken cancellationToken) =>
        (await ComputeAsync(db, sourceId, until, cancellationToken)).GetValueOrDefault(sourceId);
}
