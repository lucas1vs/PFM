using FluentValidation;
using Microsoft.EntityFrameworkCore;
using PFM.Application.Common;
using PFM.Application.Common.Errors;
using PFM.Application.Common.Persistence;
using PFM.Domain.NetWorth;

namespace PFM.Application.Reports;

/// <summary>
/// Patrimônio líquido. A consulta calcula na hora e não grava nada; o histórico são os registros mensais, criados e
/// corrigidos só por ação do usuário. Registro de outro usuário não aparece (404).
/// </summary>
public sealed class NetWorthService(
    IAppDbContext db,
    ICurrentUser currentUser,
    TimeProvider timeProvider,
    IValidator<NetWorthHistoryQuery> historyValidator,
    IValidator<CorrectNetWorthSnapshotRequest> correctValidator)
{
    public const string NotFoundMessage = "Não há patrimônio registrado nesse mês.";

    /// <summary>Situação de hoje.</summary>
    public async Task<NetWorthResponse> GetAsync(CancellationToken cancellationToken = default)
    {
        var today = BrasiliaTime.Today(timeProvider);
        return NetWorthResponse.From(today, (await LoadSheetAsync(today, cancellationToken)).Sheet);
    }

    /// <summary>Os registros do período, do mais antigo para o mais novo. Mês sem registro não aparece.</summary>
    public async Task<IReadOnlyList<NetWorthSnapshotResponse>> HistoryAsync(NetWorthHistoryQuery query, CancellationToken cancellationToken = default)
    {
        await historyValidator.ValidateAndThrowAsync(query, cancellationToken);
        return await ListAsync(ReportMonths.Parse(query.From!), ReportMonths.Parse(query.To!), cancellationToken);
    }

    public async Task<NetWorthSnapshotResponse> GetSnapshotAsync(string month, CancellationToken cancellationToken = default) =>
        await FindAsync(ReportMonths.ParseOrThrow(month), cancellationToken) ?? throw new NotFoundException(NotFoundMessage);

    /// <summary>O último mês registrado contra o registro anterior a ele, com os valores em vigor; nulo se não há registro.</summary>
    public async Task<NetWorthEvolution?> LatestEvolutionAsync(CancellationToken cancellationToken = default)
    {
        var months = await db.NetWorthSnapshots.AsNoTracking()
            .OrderByDescending(s => s.Month).Select(s => s.Month).Take(2)
            .ToListAsync(cancellationToken);
        if (months.Count == 0)
        {
            return null;
        }

        var snapshots = await ListAsync(months[^1], months[0], cancellationToken);
        var latest = snapshots[^1];
        var previous = snapshots.Count > 1 ? snapshots[0] : null;
        return new NetWorthEvolution(latest.Month, latest.Values.NetWorth, previous?.Month, previous?.Values.NetWorth,
            previous is null ? null : ExpenseReportService.Change(previous.Values.NetWorth, latest.Values.NetWorth));
    }

    /// <summary>
    /// Registra o patrimônio do fim do mês. Repetir é seguro: se o mês já tem registro, devolve o que existe, sem
    /// recalcular (<c>Created: false</c>).
    /// </summary>
    public async Task<(NetWorthSnapshotResponse Snapshot, bool Created)> GenerateAsync(
        CreateNetWorthSnapshotRequest request, CancellationToken cancellationToken = default)
    {
        var month = ReportMonths.ParseOrThrow(request.Month);
        if (await FindAsync(month, cancellationToken) is { } existing)
        {
            return (existing, false);
        }

        var userId = currentUser.UserId ?? throw new InvalidOperationException("Patrimônio sem usuário autenticado.");
        var snapshot = NetWorthSnapshot.Take(
            userId, month, await TotalsAsync(month, cancellationToken), BrasiliaTime.Today(timeProvider), timeProvider.GetUtcNow());
        db.NetWorthSnapshots.Add(snapshot);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Outra requisição registrou o mesmo mês antes (índice único): vale a dela. Qualquer outro erro segue.
            if (await FindAsync(month, cancellationToken) is { } winner)
            {
                return (winner, false);
            }

            throw;
        }

        return (NetWorthSnapshotResponse.From(snapshot, []), true);
    }

    /// <summary>
    /// Recalcula o mês com os dados de agora e registra a diferença como correção. O registro original e as correções
    /// anteriores ficam como estão. De duas correções simultâneas, a segunda dá 409.
    /// </summary>
    public async Task<NetWorthSnapshotResponse> CorrectAsync(
        string month, CorrectNetWorthSnapshotRequest request, CancellationToken cancellationToken = default)
    {
        await correctValidator.ValidateAndThrowAsync(request, cancellationToken);

        var first = ReportMonths.ParseOrThrow(month);
        var snapshot = await db.NetWorthSnapshots.SingleOrDefaultAsync(s => s.Month == first, cancellationToken)
            ?? throw new NotFoundException(NotFoundMessage);
        var corrections = await db.NetWorthCorrections.AsNoTracking()
            .Where(c => c.SnapshotId == snapshot.Id)
            .OrderBy(c => c.Number)
            .ToListAsync(cancellationToken);

        // Sem dado nenhum até a data (tudo o que havia deixou de contar), o recalculado é zero.
        var recalculated = await TotalsAsync(first, cancellationToken) ?? new NetWorthTotals(0m, 0m, 0m, 0m, 0m, 0m, 0m);
        var inForce = corrections.Count > 0 ? corrections[^1].Totals() : snapshot.Totals();
        var correction = snapshot.Correct(inForce, recalculated, request.Reason, timeProvider.GetUtcNow());

        db.NetWorthCorrections.Add(correction);
        await db.SaveChangesAsync(cancellationToken);
        return NetWorthSnapshotResponse.From(snapshot, [.. corrections, correction]);
    }

    /// <summary>Totais do fim do mês; nulo se não há dado nenhum até lá.</summary>
    private async Task<NetWorthTotals?> TotalsAsync(DateOnly month, CancellationToken cancellationToken)
    {
        var (sheet, hasData) = await LoadSheetAsync(ReportMonths.LastDay(month), cancellationToken);
        return hasData ? sheet.Totals : null;
    }

    /// <summary>
    /// Ativos e passivos numa data, lidos como um instante só: uma movimentação simultânea entra inteira ou não entra. Sem
    /// isso, um pagamento no meio das consultas juntaria o dinheiro de antes com a dívida de depois.
    /// </summary>
    private Task<(NetWorthSheet Sheet, bool HasData)> LoadSheetAsync(DateOnly date, CancellationToken cancellationToken) =>
        db.ReadConsistentlyAsync(token => NetWorthSheets.LoadAsync(db, date, token), cancellationToken);

    private async Task<NetWorthSnapshotResponse?> FindAsync(DateOnly month, CancellationToken cancellationToken) =>
        (await ListAsync(month, month, cancellationToken)).SingleOrDefault();

    private async Task<List<NetWorthSnapshotResponse>> ListAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var snapshots = await db.NetWorthSnapshots.AsNoTracking()
            .Where(s => s.Month >= from && s.Month <= to)
            .OrderBy(s => s.Month)
            .ToListAsync(cancellationToken);
        if (snapshots.Count == 0)
        {
            return [];
        }

        var corrections = (await db.NetWorthCorrections.AsNoTracking()
            .Where(c => db.NetWorthSnapshots.Any(s => s.Id == c.SnapshotId && s.Month >= from && s.Month <= to))
            .OrderBy(c => c.Number)
            .ToListAsync(cancellationToken)).ToLookup(c => c.SnapshotId);
        return snapshots.Select(s => NetWorthSnapshotResponse.From(s, corrections[s.Id].ToList())).ToList();
    }
}
