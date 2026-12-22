using FluentValidation;
using Microsoft.EntityFrameworkCore;
using PFM.Application.Common;
using PFM.Application.Common.Errors;
using PFM.Application.Common.Persistence;
using PFM.Domain.CreditCards;

namespace PFM.Application.CreditCards;

/// <summary>
/// Cadastro dos cartões do usuário autenticado. O isolamento vem do AppDbContext: o cartão de outro usuário não é
/// encontrado (404).
/// </summary>
public sealed class CreditCardService(
    IAppDbContext db,
    ICurrentUser currentUser,
    TimeProvider timeProvider,
    IValidator<CreateCreditCardRequest> createValidator,
    IValidator<UpdateCreditCardRequest> updateValidator)
{
    public const string DuplicateNameMessage = "Já existe um cartão ativo com esse nome.";
    public const string UnarchiveNameTakenMessage = "Já existe um cartão ativo com esse nome. Renomeie este cartão antes de reativá-lo.";

    /// <summary>Cartões em ordem de nome; os arquivados só com <paramref name="includeArchived"/>.</summary>
    public async Task<IReadOnlyList<CreditCardResponse>> ListAsync(bool includeArchived, CancellationToken cancellationToken = default)
    {
        var cards = await db.CreditCards.AsNoTracking()
            .Where(c => includeArchived || c.ArchivedAt == null)
            .OrderBy(c => c.Name)
            .ToListAsync(cancellationToken);
        var invoices = await db.CardInvoices.AsNoTracking().ToListAsync(cancellationToken);
        var statements = await CardStatements.ComputeAsync(db, cardId: null, invoices, cancellationToken);
        var byCard = invoices.ToLookup(i => i.CardId);
        return cards.Select(c => Response(c, byCard[c.Id], statements.GetValueOrDefault(c.Id))).ToList();
    }

    public async Task<CreditCardResponse> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        await ResponseAsync(await FindAsync(id, cancellationToken, tracking: false), cancellationToken);

    public async Task<CreditCardResponse> CreateAsync(CreateCreditCardRequest request, CancellationToken cancellationToken = default)
    {
        await createValidator.ValidateAndThrowAsync(request, cancellationToken);

        var card = CreditCard.Create(UserId(), request.Name!, request.Limit!.Value, request.ClosingDay!.Value, request.DueDay!.Value, timeProvider.GetUtcNow());
        await EnsureNameIsFreeAsync(card, DuplicateNameMessage, cancellationToken);

        db.CreditCards.Add(card);
        await db.SaveChangesAsync(cancellationToken);
        return Response(card, [], statement: null);
    }

    /// <summary>
    /// Nome, limite e dias. Os dias novos valem a partir do próximo ciclo: a fatura atual e as passadas não mudam
    /// (<see cref="BillingCalendar.ChangeDays"/>).
    /// </summary>
    public async Task<CreditCardResponse> UpdateAsync(Guid id, UpdateCreditCardRequest request, CancellationToken cancellationToken = default)
    {
        await updateValidator.ValidateAndThrowAsync(request, cancellationToken);

        var card = await FindAsync(id, cancellationToken);
        if (request.Name is not null)
        {
            card.Rename(request.Name);
            if (!card.IsArchived)
            {
                await EnsureNameIsFreeAsync(card, DuplicateNameMessage, cancellationToken);
            }
        }

        if (request.Limit is decimal limit)
        {
            card.ChangeLimit(limit);
        }

        if (request.ClosingDay is not null || request.DueDay is not null)
        {
            var invoices = await db.CardInvoices.Where(i => i.CardId == id).ToListAsync(cancellationToken);
            var calendar = new BillingCalendar(card, invoices, timeProvider.GetUtcNow());
            calendar.ChangeDays(request.ClosingDay ?? card.ClosingDay, request.DueDay ?? card.DueDay, BrasiliaTime.Today(timeProvider));
            db.CardInvoices.AddRange(calendar.Created);
        }

        await db.SaveChangesAsync(cancellationToken);
        return await ResponseAsync(card, cancellationToken);
    }

    public async Task ArchiveAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var card = await FindAsync(id, cancellationToken);
        card.Archive(timeProvider.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task UnarchiveAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var card = await FindAsync(id, cancellationToken);
        card.Unarchive();
        await EnsureNameIsFreeAsync(card, UnarchiveNameTakenMessage, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Cartão do usuário (o de outro usuário não aparece: 404).</summary>
    internal async Task<CreditCard> FindAsync(Guid id, CancellationToken cancellationToken, bool tracking = true)
    {
        var query = tracking ? db.CreditCards : db.CreditCards.AsNoTracking();
        return await query.SingleOrDefaultAsync(c => c.Id == id, cancellationToken) ?? throw new NotFoundException("Cartão não encontrado.");
    }

    private async Task<CreditCardResponse> ResponseAsync(CreditCard card, CancellationToken cancellationToken)
    {
        var invoices = await db.CardInvoices.AsNoTracking().Where(i => i.CardId == card.Id).ToListAsync(cancellationToken);
        return Response(card, invoices, await CardStatements.OfAsync(db, card.Id, invoices, cancellationToken));
    }

    private CreditCardResponse Response(CreditCard card, IEnumerable<CardInvoice> invoices, CardStatement? statement)
    {
        var used = statement?.UsedLimit ?? 0m;
        var (closing, due) = new BillingCalendar(card, invoices, timeProvider.GetUtcNow()).CurrentDates(BrasiliaTime.Today(timeProvider));
        return new CreditCardResponse(card.Id, card.Name, card.Limit, used, card.Limit - used, card.ClosingDay, card.DueDay,
            closing, due, card.ArchivedAt, card.CreatedAt);
    }

    /// <summary>Nome único entre os ativos, sem diferenciar maiúsculas; o índice único filtrado barra a corrida (409).</summary>
    private async Task EnsureNameIsFreeAsync(CreditCard card, string message, CancellationToken cancellationToken)
    {
        if (await db.CreditCards.AnyAsync(c => c.ArchivedAt == null && c.Name == card.Name && c.Id != card.Id, cancellationToken))
        {
            throw new DuplicateNameException(message);
        }
    }

    private Guid UserId() => currentUser.UserId
        ?? throw new InvalidOperationException("Cartão sem usuário autenticado.");
}
