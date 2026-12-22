using Microsoft.EntityFrameworkCore;
using PFM.Application.Common.Persistence;
using PFM.Domain.InstallmentPlans;

namespace PFM.Application.InstallmentPlans;

/// <summary>Monta os compromissos do usuário em três consultas, seja um ou todos.</summary>
internal static class PlanStatements
{
    /// <summary>
    /// O compromisso é lido antes das parcelas e dos pagamentos: se outra operação gravar no meio, o <c>rowversion</c>
    /// lido não bate mais e a gravação falha (409).
    /// </summary>
    public static async Task<List<PlanStatement>> LoadAsync(
        IAppDbContext db, Guid? planId, bool tracking, CancellationToken cancellationToken)
    {
        var plans = await (tracking ? db.InstallmentPlans : db.InstallmentPlans.AsNoTracking())
            .Where(p => planId == null || p.Id == planId)
            .OrderBy(p => p.CreatedAt).ThenBy(p => p.Id)
            .ToListAsync(cancellationToken);
        if (plans.Count == 0)
        {
            return [];
        }

        var installments = (await (tracking ? db.PlanInstallments : db.PlanInstallments.AsNoTracking())
            .Where(i => planId == null || i.PlanId == planId)
            .ToListAsync(cancellationToken)).ToLookup(i => i.PlanId);

        // Só os pagamentos que valem: o lançamento não foi estornado.
        var payments = (await db.InstallmentPayments.AsNoTracking()
            .Where(p => planId == null || p.PlanId == planId)
            .Join(db.Transactions.Where(t => t.ReversedAt == null), p => p.TransactionId, t => t.Id, (p, t) => new { Item = p, t.Amount, t.Date })
            .ToListAsync(cancellationToken))
            .GroupBy(x => x.Item.TransactionId)
            .Select(g => new ActivePayment(g.Key, g.First().Amount, g.First().Date, g.Select(x => x.Item).ToList()))
            .ToLookup(p => p.Items[0].PlanId);

        return plans.Select(p => new PlanStatement(p, installments[p.Id], payments[p.Id])).ToList();
    }
}
