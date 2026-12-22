using Microsoft.EntityFrameworkCore;
using PFM.Application.Common.Persistence;
using PFM.Domain.SavingsBoxes;
using PFM.Domain.Transactions;

namespace PFM.Application.FinancialSources;

/// <summary>
/// Saldo das fontes (e das caixinhas, que são fontes), somado no banco (o saldo não é armazenado). Mesma regra de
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

        var asOrigin = OriginEffects(confirmed.Where(t => sourceId == null || t.SourceId == sourceId))
            .GroupBy(e => e.SourceId)
            .Select(g => new { SourceId = g.Key, Total = g.Sum(e => e.Amount) });
        var asDestination = DestinationEffects(confirmed.Where(t => sourceId == null || t.DestinationSourceId == sourceId))
            .GroupBy(e => e.SourceId)
            .Select(g => new { SourceId = g.Key, Total = g.Sum(e => e.Amount) });

        var balances = await asOrigin.ToDictionaryAsync(x => x.SourceId, x => x.Total, cancellationToken);
        foreach (var incoming in await asDestination.ToListAsync(cancellationToken))
        {
            balances[incoming.SourceId] = balances.GetValueOrDefault(incoming.SourceId) + incoming.Total;
        }

        return balances;
    }

    public static async Task<decimal> OfAsync(IAppDbContext db, Guid sourceId, DateOnly? until, CancellationToken cancellationToken) =>
        (await ComputeAsync(db, sourceId, until, cancellationToken)).GetValueOrDefault(sourceId);

    /// <summary>Quanto o saldo de cada fonte pedida mudou em cada dia com lançamento.</summary>
    public static async Task<ILookup<Guid, DailyChange>> DailyAsync(
        IAppDbContext db, IReadOnlyCollection<Guid> sourceIds, CancellationToken cancellationToken)
    {
        var confirmed = db.Transactions.AsNoTracking().Where(t => t.Status == TransactionStatus.Confirmed);
        var rows = await OriginEffects(confirmed.Where(t => sourceIds.Contains(t.SourceId)))
            .Concat(DestinationEffects(confirmed.Where(t => t.DestinationSourceId != null && sourceIds.Contains(t.DestinationSourceId.Value))))
            .GroupBy(e => new { e.SourceId, e.Date })
            .Select(g => new { g.Key.SourceId, g.Key.Date, Total = g.Sum(e => e.Amount) })
            .ToListAsync(cancellationToken);
        return rows.ToLookup(r => r.SourceId, r => new DailyChange(r.Date, r.Total));
    }

    private static IQueryable<Effect> OriginEffects(IQueryable<Transaction> confirmed) => confirmed.Select(t => new Effect
    {
        SourceId = t.SourceId,
        Date = t.Date,
        Amount = t.Type == TransactionType.Income || t.Type == TransactionType.Adjustment
            ? (t.ReversalOfId == null ? t.Amount : -t.Amount)
            : (t.ReversalOfId == null ? -t.Amount : t.Amount),
    });

    private static IQueryable<Effect> DestinationEffects(IQueryable<Transaction> confirmed) => confirmed
        .Where(t => t.Type == TransactionType.Transfer && t.DestinationSourceId != null)
        .Select(t => new Effect
        {
            SourceId = t.DestinationSourceId!.Value,
            Date = t.Date,
            Amount = t.ReversalOfId == null ? t.Amount : -t.Amount,
        });

    /// <summary>Efeito de um lançamento no saldo de uma fonte.</summary>
    private sealed class Effect
    {
        public Guid SourceId { get; init; }

        public DateOnly Date { get; init; }

        public decimal Amount { get; init; }
    }
}
