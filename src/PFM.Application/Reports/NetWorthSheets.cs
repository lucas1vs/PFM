using Microsoft.EntityFrameworkCore;
using PFM.Application.Common.Persistence;
using PFM.Application.CreditCards;
using PFM.Application.FinancialSources;
using PFM.Application.InstallmentPlans;
using PFM.Domain.NetWorth;

namespace PFM.Application.Reports;

/// <summary>
/// Monta o patrimônio ao fim de um dia com as somas que já existem: saldos (<see cref="SourceBalances"/>), dívida dos
/// cartões (<see cref="CardStatements"/>) e parcelas em aberto (<see cref="PlanStatements"/>). Poucas consultas, qualquer
/// que seja o tamanho do histórico. Dados de outro usuário ficam de fora pelo filtro global.
/// </summary>
internal static class NetWorthSheets
{
    /// <summary><c>HasData</c>: já havia algum lançamento confirmado, compra ou parcela em aberto nessa data.</summary>
    public static async Task<(NetWorthSheet Sheet, bool HasData)> LoadAsync(
        IAppDbContext db, DateOnly date, CancellationToken cancellationToken)
    {
        var balances = await SourceBalances.ComputeAsync(db, sourceId: null, until: date, cancellationToken);
        var debts = await CardStatements.DebtsAsync(db, date, cancellationToken);
        var remaining = await PlanStatements.RemainingAsync(db, date, cancellationToken);

        // Arquivadas também contam: o dinheiro (ou a dívida) continua existindo.
        var sources = await db.FinancialSources.AsNoTracking()
            .OrderBy(s => s.Name).ThenBy(s => s.Id)
            .Select(s => new { s.Id, s.Name, s.Type })
            .ToListAsync(cancellationToken);
        var cards = await db.CreditCards.AsNoTracking()
            .OrderBy(c => c.Name).ThenBy(c => c.Id)
            .Select(c => new { c.Id, c.Name })
            .ToListAsync(cancellationToken);
        var plans = await db.InstallmentPlans.AsNoTracking()
            .OrderBy(p => p.Description).ThenBy(p => p.Id)
            .Select(p => new { p.Id, p.Description })
            .ToListAsync(cancellationToken);

        var sheet = new NetWorthSheet(
            sources.Select(s => new NetWorthItem(s.Id, s.Name, balances.GetValueOrDefault(s.Id), s.Type)),
            cards.Select(c => new NetWorthItem(c.Id, c.Name, debts.GetValueOrDefault(c.Id))),
            plans.Select(p => new NetWorthItem(p.Id, p.Description, remaining.GetValueOrDefault(p.Id))));
        return (sheet, balances.Count > 0 || debts.Count > 0 || remaining.Count > 0);
    }
}
