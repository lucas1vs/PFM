using FluentValidation;
using Microsoft.EntityFrameworkCore;
using PFM.Application.Common;
using PFM.Application.Common.Errors;
using PFM.Application.Common.Persistence;
using PFM.Domain.Accounts;

namespace PFM.Application.FinancialSources;

/// <summary>
/// Casos de uso das fontes financeiras do usuário autenticado.
/// O isolamento por usuário vem do AppDbContext (filtro nas consultas e proteção de dono no SaveChanges):
/// a fonte de outro usuário simplesmente não é encontrada (404). As caixinhas também não aparecem aqui: têm rotas próprias.
/// </summary>
public sealed class FinancialSourceService(
    IAppDbContext db,
    ICurrentUser currentUser,
    TimeProvider timeProvider,
    IValidator<CreateFinancialSourceRequest> createValidator,
    IValidator<RenameFinancialSourceRequest> renameValidator)
{
    public const string DuplicateNameMessage = "Já existe uma fonte financeira ou caixinha ativa com esse nome.";
    public const string UnarchiveNameTakenMessage = "Já existe uma fonte financeira ou caixinha ativa com esse nome. Renomeie esta fonte antes de reativá-la.";

    /// <summary>Fontes do usuário em ordem de nome; as arquivadas só com <paramref name="includeArchived"/>.</summary>
    public async Task<IReadOnlyList<FinancialSourceResponse>> ListAsync(bool includeArchived, CancellationToken cancellationToken = default)
    {
        var query = db.FinancialSources.AsNoTracking().Where(source => source.Type != FinancialSourceType.SavingsBox);
        if (!includeArchived)
        {
            query = query.Where(source => source.ArchivedAt == null);
        }

        var sources = await query.OrderBy(source => source.Name).ToListAsync(cancellationToken);
        var balances = await SourceBalances.ComputeAsync(db, sourceId: null, until: null, cancellationToken);
        return sources.Select(source => FinancialSourceResponse.From(source, balances.GetValueOrDefault(source.Id))).ToList();
    }

    public async Task<FinancialSourceResponse> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        await WithBalanceAsync(await FindAsync(id, cancellationToken, tracking: false), cancellationToken);

    /// <summary>
    /// Saldo ao fim do dia <paramref name="date"/> (sem data: hoje, no horário de Brasília). Vale também para fonte
    /// arquivada. Data futura dá o saldo de hoje, porque só lançamento confirmado entra e ele nunca é futuro.
    /// </summary>
    public async Task<FinancialSourceBalanceResponse> GetBalanceAsync(Guid id, DateOnly? date, CancellationToken cancellationToken = default)
    {
        var source = await FindAsync(id, cancellationToken, tracking: false);
        var day = date ?? BrasiliaTime.Today(timeProvider);
        return new FinancialSourceBalanceResponse(source.Id, day, await SourceBalances.OfAsync(db, source.Id, day, cancellationToken));
    }

    public async Task<FinancialSourceResponse> CreateAsync(CreateFinancialSourceRequest request, CancellationToken cancellationToken = default)
    {
        await createValidator.ValidateAndThrowAsync(request, cancellationToken);

        var source = FinancialSource.Create(UserId(), request.Name!, request.Type!.Value, timeProvider.GetUtcNow());
        await EnsureNameIsFreeAsync(db, source.Name, exceptId: null, DuplicateNameMessage, cancellationToken);

        db.FinancialSources.Add(source);
        await db.SaveChangesAsync(cancellationToken);
        return FinancialSourceResponse.From(source, balance: 0m);
    }

    /// <summary>Só o nome muda; o tipo é imutável. Fonte arquivada pode repetir o nome de outra (não está ativa).</summary>
    public async Task<FinancialSourceResponse> RenameAsync(Guid id, RenameFinancialSourceRequest request, CancellationToken cancellationToken = default)
    {
        await renameValidator.ValidateAndThrowAsync(request, cancellationToken);

        var source = await FindAsync(id, cancellationToken);
        source.Rename(request.Name!);
        if (!source.IsArchived)
        {
            await EnsureNameIsFreeAsync(db, source.Name, exceptId: source.Id, DuplicateNameMessage, cancellationToken);
        }

        await db.SaveChangesAsync(cancellationToken);
        return await WithBalanceAsync(source, cancellationToken);
    }

    public async Task ArchiveAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var source = await FindAsync(id, cancellationToken);
        source.Archive(timeProvider.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Reativar exige que o nome esteja livre entre as ativas (409 se outra fonte ativa já o usa).</summary>
    public async Task UnarchiveAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var source = await FindAsync(id, cancellationToken);
        source.Unarchive();
        await EnsureNameIsFreeAsync(db, source.Name, exceptId: source.Id, UnarchiveNameTakenMessage, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task<FinancialSourceResponse> WithBalanceAsync(FinancialSource source, CancellationToken cancellationToken) =>
        FinancialSourceResponse.From(source, await SourceBalances.OfAsync(db, source.Id, until: null, cancellationToken));

    private async Task<FinancialSource> FindAsync(Guid id, CancellationToken cancellationToken, bool tracking = true)
    {
        var query = tracking ? db.FinancialSources : db.FinancialSources.AsNoTracking();
        return await query.SingleOrDefaultAsync(source => source.Id == id && source.Type != FinancialSourceType.SavingsBox, cancellationToken) ?? throw new NotFoundException();
    }

    /// <summary>
    /// Nome único entre as fontes e caixinhas ATIVAS do usuário, sem diferenciar maiúsculas (a coluna usa collation que não
    /// diferencia). Arquivadas não contam. Duas requisições simultâneas são barradas pelo índice único filtrado
    /// (também 409).
    /// </summary>
    internal static async Task EnsureNameIsFreeAsync(
        IAppDbContext db, string name, Guid? exceptId, string message, CancellationToken cancellationToken)
    {
        if (await db.FinancialSources.AnyAsync(source => source.ArchivedAt == null && source.Name == name && source.Id != exceptId, cancellationToken))
        {
            throw new DuplicateNameException(message);
        }
    }

    private Guid UserId() => currentUser.UserId
        ?? throw new InvalidOperationException("Fonte financeira sem usuário autenticado.");
}
