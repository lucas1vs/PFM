using FluentValidation;
using Microsoft.EntityFrameworkCore;
using PFM.Application.Common;
using PFM.Application.Common.Errors;
using PFM.Application.Common.Persistence;
using PFM.Application.Transactions;
using PFM.Domain.CreditCards;

namespace PFM.Application.CreditCards;

/// <summary>
/// Compras no cartão e estornos delas. Nenhuma destas operações cria lançamento nem mexe no saldo de uma fonte.
/// <para>
/// Concorrência: o cartão é carregado antes das somas e alterado na mesma gravação
/// (<see cref="CreditCard.RegisterOperation"/>). Se outra operação do cartão gravar no meio, o <c>rowversion</c>
/// não bate e esta falha inteira (409), sem usar um limite que já foi ocupado.
/// </para>
/// </summary>
public sealed class CardPurchaseService(
    IAppDbContext db,
    CreditCardService cards,
    TransactionService transactions,
    TimeProvider timeProvider,
    IValidator<CreateCardPurchaseRequest> createValidator,
    IValidator<UpdateCardPurchaseRequest> updateValidator,
    IValidator<RefundCardPurchaseRequest> refundValidator,
    IValidator<CardPurchaseQuery> queryValidator)
{
    public async Task<PagedResponse<CardPurchaseResponse>> ListAsync(Guid cardId, CardPurchaseQuery query, CancellationToken cancellationToken = default)
    {
        await queryValidator.ValidateAndThrowAsync(query, cancellationToken);
        await cards.FindAsync(cardId, cancellationToken, tracking: false);

        var purchases = db.CardPurchases.AsNoTracking()
            .Where(p => p.CardId == cardId && p.Date >= query.From!.Value && p.Date <= query.To!.Value);
        var total = await purchases.CountAsync(cancellationToken);
        var page = await purchases
            .OrderByDescending(p => p.Date).ThenByDescending(p => p.CreatedAt).ThenByDescending(p => p.Id)
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .ToListAsync(cancellationToken);

        var ids = page.Select(p => p.Id).ToList();
        var refunded = await db.CardRefunds.AsNoTracking()
            .Where(r => ids.Contains(r.PurchaseId))
            .GroupBy(r => r.PurchaseId)
            .Select(g => new { g.Key, Total = g.Sum(r => r.Amount) })
            .ToDictionaryAsync(x => x.Key, x => x.Total, cancellationToken);

        return new PagedResponse<CardPurchaseResponse>(
            page.Select(p => Response(p, refunded.GetValueOrDefault(p.Id))).ToList(), query.Page, query.PageSize, total);
    }

    public async Task<CardPurchaseDetailResponse> GetAsync(Guid cardId, Guid purchaseId, CancellationToken cancellationToken = default) =>
        await DetailAsync(await FindAsync(cardId, purchaseId, cancellationToken, tracking: false), cancellationToken);

    /// <summary>Compra, parcelas, faturas que faltarem e cartão, num único SaveChanges.</summary>
    public async Task<CardPurchaseDetailResponse> CreateAsync(Guid cardId, CreateCardPurchaseRequest request, CancellationToken cancellationToken = default)
    {
        await createValidator.ValidateAndThrowAsync(request, cancellationToken);

        var (today, now) = Clock();
        var card = await cards.FindAsync(cardId, cancellationToken);
        var (category, parent) = await transactions.CategoryAsync(request.CategoryId!.Value, cancellationToken);
        var invoices = await InvoicesAsync(cardId, cancellationToken);
        var calendar = new BillingCalendar(card, invoices, now);
        var used = (await CardStatements.OfAsync(db, cardId, invoices, cancellationToken)).UsedLimit;

        var (purchase, installments) = CardPurchase.Register(card, calendar, category, parent, request.Description!,
            request.TotalAmount!.Value, request.Date!.Value, request.Installments ?? 1, used, today, now);

        db.CardInvoices.AddRange(calendar.Created);
        db.CardPurchases.Add(purchase);
        db.CardInstallments.AddRange(installments);
        await db.SaveChangesAsync(cancellationToken);
        return await DetailAsync(purchase, cancellationToken);
    }

    /// <summary>Descrição e categoria, inclusive de cartão arquivado. O resto só com estorno.</summary>
    public async Task<CardPurchaseDetailResponse> UpdateAsync(
        Guid cardId, Guid purchaseId, UpdateCardPurchaseRequest request, CancellationToken cancellationToken = default)
    {
        await updateValidator.ValidateAndThrowAsync(request, cancellationToken);

        var purchase = await FindAsync(cardId, purchaseId, cancellationToken);
        if (request.Description is not null)
        {
            purchase.Describe(request.Description);
        }

        if (request.CategoryId is Guid categoryId)
        {
            var (category, parent) = await transactions.CategoryAsync(categoryId, cancellationToken);
            purchase.Recategorize(category, parent);
        }

        await db.SaveChangesAsync(cancellationToken);
        return await DetailAsync(purchase, cancellationToken);
    }

    /// <summary>Estorno total (sem valor: tudo o que falta) ou parcial, como crédito na fatura da data dele.</summary>
    public async Task<CardRefundResponse> RefundAsync(
        Guid cardId, Guid purchaseId, RefundCardPurchaseRequest request, CancellationToken cancellationToken = default)
    {
        await refundValidator.ValidateAndThrowAsync(request, cancellationToken);

        var (today, now) = Clock();
        var card = await cards.FindAsync(cardId, cancellationToken);
        var purchase = await FindAsync(cardId, purchaseId, cancellationToken);
        var refunded = await db.CardRefunds.Where(r => r.PurchaseId == purchaseId).SumAsync(r => r.Amount, cancellationToken);
        var calendar = new BillingCalendar(card, await InvoicesAsync(cardId, cancellationToken), now);

        // Sem valor e já toda estornada: o domínio recusa antes de olhar o valor.
        var refund = purchase.Refund(card, calendar, request.Amount ?? purchase.TotalAmount - refunded, refunded,
            request.Date ?? today, request.Description, today, now);

        db.CardInvoices.AddRange(calendar.Created);
        db.CardRefunds.Add(refund);
        await db.SaveChangesAsync(cancellationToken);
        return CardRefundResponse.From(refund);
    }

    private Task<List<CardInvoice>> InvoicesAsync(Guid cardId, CancellationToken cancellationToken) =>
        db.CardInvoices.Where(i => i.CardId == cardId).ToListAsync(cancellationToken);

    private async Task<CardPurchase> FindAsync(Guid cardId, Guid purchaseId, CancellationToken cancellationToken, bool tracking = true)
    {
        var query = tracking ? db.CardPurchases : db.CardPurchases.AsNoTracking();
        return await query.SingleOrDefaultAsync(p => p.Id == purchaseId && p.CardId == cardId, cancellationToken)
            ?? throw new NotFoundException("Compra não encontrada.");
    }

    private async Task<CardPurchaseDetailResponse> DetailAsync(CardPurchase purchase, CancellationToken cancellationToken)
    {
        var installments = await db.CardInstallments.AsNoTracking()
            .Where(i => i.PurchaseId == purchase.Id)
            .Join(db.CardInvoices, i => i.InvoiceId, v => v.Id, (i, v) => new { i.Number, i.Amount, v.Id, v.ClosingDate, v.DueDate })
            .OrderBy(x => x.Number)
            .Select(x => new PurchaseInstallmentResponse(x.Number, x.Amount, x.Id, x.ClosingDate, x.DueDate))
            .ToListAsync(cancellationToken);
        var refunds = await db.CardRefunds.AsNoTracking()
            .Where(r => r.PurchaseId == purchase.Id)
            .OrderBy(r => r.Date).ThenBy(r => r.CreatedAt)
            .ToListAsync(cancellationToken);
        return new CardPurchaseDetailResponse(Response(purchase, refunds.Sum(r => r.Amount)), installments, refunds.Select(CardRefundResponse.From).ToList());
    }

    private static CardPurchaseResponse Response(CardPurchase p, decimal refunded) =>
        new(p.Id, p.CardId, p.Description, p.TotalAmount, refunded, p.Date, p.InstallmentCount, p.CategoryId, p.CreatedAt);

    private (DateOnly Today, DateTimeOffset Now) Clock() => (BrasiliaTime.Today(timeProvider), timeProvider.GetUtcNow());
}
