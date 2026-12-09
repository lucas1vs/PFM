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
/// a fonte de outro usuário simplesmente não é encontrada (404).
/// </summary>
public sealed class FinancialSourceService(
    IAppDbContext db,
    ICurrentUser currentUser,
    TimeProvider timeProvider,
    IValidator<CreateFinancialSourceRequest> createValidator,
    IValidator<RenameFinancialSourceRequest> renameValidator)
{
    public const string DuplicateNameMessage = "Já existe uma fonte financeira com esse nome.";

    /// <summary>Fontes do usuário em ordem de nome; as arquivadas só com <paramref name="includeArchived"/>.</summary>
    public async Task<IReadOnlyList<FinancialSourceResponse>> ListAsync(bool includeArchived, CancellationToken cancellationToken = default)
    {
        var query = db.FinancialSources.AsNoTracking();
        if (!includeArchived)
        {
            query = query.Where(source => source.ArchivedAt == null);
        }

        var sources = await query.OrderBy(source => source.Name).ToListAsync(cancellationToken);
        return sources.Select(FinancialSourceResponse.From).ToList();
    }

    public async Task<FinancialSourceResponse> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        FinancialSourceResponse.From(await FindAsync(id, cancellationToken, tracking: false));

    public async Task<FinancialSourceResponse> CreateAsync(CreateFinancialSourceRequest request, CancellationToken cancellationToken = default)
    {
        await createValidator.ValidateAndThrowAsync(request, cancellationToken);

        var source = FinancialSource.Create(UserId(), request.Name!, request.Type!.Value, timeProvider.GetUtcNow());
        await EnsureNameIsFreeAsync(source.Name, exceptId: null, cancellationToken);

        db.FinancialSources.Add(source);
        await db.SaveChangesAsync(cancellationToken);
        return FinancialSourceResponse.From(source);
    }

    /// <summary>Só o nome muda; o tipo é imutável.</summary>
    public async Task<FinancialSourceResponse> RenameAsync(Guid id, RenameFinancialSourceRequest request, CancellationToken cancellationToken = default)
    {
        await renameValidator.ValidateAndThrowAsync(request, cancellationToken);

        var source = await FindAsync(id, cancellationToken);
        source.Rename(request.Name!);
        await EnsureNameIsFreeAsync(source.Name, exceptId: source.Id, cancellationToken);

        await db.SaveChangesAsync(cancellationToken);
        return FinancialSourceResponse.From(source);
    }

    public async Task ArchiveAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var source = await FindAsync(id, cancellationToken);
        source.Archive(timeProvider.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task UnarchiveAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var source = await FindAsync(id, cancellationToken);
        source.Unarchive();
        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task<FinancialSource> FindAsync(Guid id, CancellationToken cancellationToken, bool tracking = true)
    {
        var query = tracking ? db.FinancialSources : db.FinancialSources.AsNoTracking();
        return await query.SingleOrDefaultAsync(source => source.Id == id, cancellationToken) ?? throw new NotFoundException();
    }

    /// <summary>
    /// Nome único entre as fontes do usuário (inclusive arquivadas), sem diferenciar maiúsculas: a coluna usa
    /// collation que não diferencia. Duas requisições simultâneas são barradas pelo índice único (também 409).
    /// </summary>
    private async Task EnsureNameIsFreeAsync(string name, Guid? exceptId, CancellationToken cancellationToken)
    {
        if (await db.FinancialSources.AnyAsync(source => source.Name == name && source.Id != exceptId, cancellationToken))
        {
            throw new DuplicateNameException(DuplicateNameMessage);
        }
    }

    private Guid UserId() => currentUser.UserId
        ?? throw new InvalidOperationException("Fonte financeira sem usuário autenticado.");
}
