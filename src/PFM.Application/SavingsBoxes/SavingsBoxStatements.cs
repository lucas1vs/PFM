using Microsoft.EntityFrameworkCore;
using PFM.Application.Common.Errors;
using PFM.Application.Common.Persistence;
using PFM.Application.FinancialSources;
using PFM.Domain.SavingsBoxes;

namespace PFM.Application.SavingsBoxes;

/// <summary>Carrega caixinhas prontas para movimentar. A de outro usuário não aparece.</summary>
internal static class SavingsBoxStatements
{
    public const string NotFoundMessage = "Caixinha não encontrada.";

    /// <summary>
    /// A caixinha é lida antes dos lançamentos: se outra operação gravar no meio, o <c>rowversion</c> lido não bate mais e
    /// a gravação falha (409). Id que não é de caixinha é ignorado.
    /// </summary>
    public static async Task<Dictionary<Guid, SavingsBoxStatement>> LoadAsync(
        IAppDbContext db, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        var boxes = await db.SavingsBoxes.Where(b => ids.Contains(b.Id)).ToListAsync(cancellationToken);
        if (boxes.Count == 0)
        {
            return [];
        }

        var found = boxes.Select(b => b.Id).ToList();
        var accounts = await db.FinancialSources.Where(s => found.Contains(s.Id)).ToDictionaryAsync(s => s.Id, cancellationToken);
        var days = await SourceBalances.DailyAsync(db, found, cancellationToken);
        return boxes.ToDictionary(b => b.Id, b => new SavingsBoxStatement(b, accounts[b.Id], days[b.Id]));
    }

    public static async Task<SavingsBoxStatement> FindAsync(IAppDbContext db, Guid id, CancellationToken cancellationToken) =>
        (await LoadAsync(db, [id], cancellationToken)).GetValueOrDefault(id) ?? throw new NotFoundException(NotFoundMessage);
}
