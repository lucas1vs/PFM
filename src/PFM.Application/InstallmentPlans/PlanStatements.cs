using Microsoft.EntityFrameworkCore;
using PFM.Application.Common;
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

    /// <summary>
    /// Quanto faltava pagar em cada compromisso ao fim do dia; o quitado não aparece. Com a data de hoje, é o
    /// <see cref="PlanStatement.Remaining"/>. Para uma data passada:
    /// <list type="bullet">
    /// <item>o compromisso conta desde o cadastro ou desde o primeiro vencimento, o que vier antes;</item>
    /// <item>pagamento e estorno valem pela data do lançamento; cancelamento e mudança de valor, pelo dia em que foram feitos;</item>
    /// <item>parcela paga antes do PFM nunca conta, porque a data do pagamento não é conhecida.</item>
    /// </list>
    /// </summary>
    public static async Task<Dictionary<Guid, decimal>> RemainingAsync(IAppDbContext db, DateOnly date, CancellationToken cancellationToken)
    {
        var end = BrasiliaTime.EndOf(date);
        var open = await db.PlanInstallments.AsNoTracking()
            .Where(i => !i.PaidBeforeTracking && (i.CanceledAt == null || i.CanceledAt >= end))
            .Where(i => db.InstallmentPlans.Any(p => p.Id == i.PlanId && (p.CreatedAt < end || p.FirstDueDate <= date)))
            .Where(i => !db.InstallmentPayments.Any(p => p.InstallmentId == i.Id
                && db.Transactions.Any(t => t.Id == p.TransactionId && t.Date <= date)
                && !db.Transactions.Any(r => r.ReversalOfId == p.TransactionId && r.Date <= date)))
            .Select(i => new
            {
                i.PlanId,
                // Mudou depois da data: o valor de então é o anterior à primeira mudança posterior.
                Amount = db.InstallmentChanges.Where(c => c.InstallmentId == i.Id && c.CreatedAt >= end)
                    .OrderBy(c => c.CreatedAt).Select(c => (decimal?)c.PreviousAmount).FirstOrDefault() ?? i.Amount,
            })
            .ToListAsync(cancellationToken);
        return open.GroupBy(i => i.PlanId).ToDictionary(g => g.Key, g => g.Sum(i => i.Amount));
    }
}
