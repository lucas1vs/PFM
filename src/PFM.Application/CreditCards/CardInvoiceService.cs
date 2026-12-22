using FluentValidation;
using Microsoft.EntityFrameworkCore;
using PFM.Application.Common;
using PFM.Application.Common.Errors;
using PFM.Application.Common.Persistence;
using PFM.Application.Transactions;
using PFM.Domain.CreditCards;

namespace PFM.Application.CreditCards;

/// <summary>
/// Faturas (valores e situação calculados na consulta) e o pagamento delas. O pagamento é um lançamento criado pelo
/// <see cref="TransactionService"/>; é desfeito pelo estorno de lançamento que já existe, e a fatura volta a dever.
/// </summary>
public sealed class CardInvoiceService(
    IAppDbContext db,
    CreditCardService cards,
    TransactionService transactions,
    TimeProvider timeProvider,
    IValidator<PayCardInvoiceRequest> payValidator)
{
    /// <summary>
    /// Faturas do cartão, da mais antiga para a mais nova, inclusive as futuras com parcelas. As que não têm nenhum
    /// movimento nem crédito ficam de fora, salvo a do ciclo atual, que aparece sempre: se ainda não foi gravada, é
    /// calculada só para a resposta (sem id e sem gravar nada).
    /// </summary>
    public async Task<IReadOnlyList<CardInvoiceResponse>> ListAsync(Guid cardId, CancellationToken cancellationToken = default)
    {
        var card = await cards.FindAsync(cardId, cancellationToken, tracking: false);
        var today = BrasiliaTime.Today(timeProvider);
        var invoices = await InvoicesAsync(cardId, cancellationToken);
        var calendar = new BillingCalendar(card, invoices, timeProvider.GetUtcNow());
        var current = calendar.InvoiceFor(today);
        var statement = await CardStatements.OfAsync(db, cardId, [.. invoices, .. calendar.Created], cancellationToken);
        return statement.Invoices
            .Where(i => i.Entries.Installments != 0m || i.Entries.Refunds != 0m || i.Entries.Payments != 0m || i.CreditFromPrevious != 0m
                || i.Invoice == current)
            .Select(i => CardInvoiceResponse.From(i, today, saved: !calendar.Created.Contains(i.Invoice)))
            .ToList();
    }

    public async Task<CardInvoiceDetailResponse> GetAsync(Guid cardId, Guid invoiceId, CancellationToken cancellationToken = default)
    {
        await cards.FindAsync(cardId, cancellationToken, tracking: false);
        var statement = await StatementAsync(cardId, cancellationToken);
        var invoice = statement.Invoices.SingleOrDefault(i => i.Invoice.Id == invoiceId) ?? throw InvoiceNotFound();

        var installments = await db.CardInstallments.AsNoTracking()
            .Where(i => i.InvoiceId == invoiceId)
            .Join(db.CardPurchases, i => i.PurchaseId, p => p.Id, (i, p) => new { i, p })
            .OrderBy(x => x.p.Date).ThenBy(x => x.p.CreatedAt).ThenBy(x => x.p.Id)
            .Select(x => new InvoiceInstallmentResponse(
                x.p.Id, x.p.Description, x.p.Date, x.p.CategoryId, x.i.Number, x.p.InstallmentCount, x.i.Amount))
            .ToListAsync(cancellationToken);
        var refunds = await db.CardRefunds.AsNoTracking()
            .Where(r => r.InvoiceId == invoiceId)
            .OrderBy(r => r.Date).ThenBy(r => r.CreatedAt)
            .ToListAsync(cancellationToken);
        var payments = await db.Transactions.AsNoTracking()
            .Where(t => t.CardInvoiceId == invoiceId)
            .OrderBy(t => t.Date).ThenBy(t => t.CreatedAt)
            .ToListAsync(cancellationToken);

        return new CardInvoiceDetailResponse(
            CardInvoiceResponse.From(invoice, BrasiliaTime.Today(timeProvider)),
            installments,
            refunds.Select(CardRefundResponse.From).ToList(),
            payments.Select(TransactionResponse.From).ToList());
    }

    /// <summary>
    /// Paga, no todo ou em parte. O cartão é carregado antes das somas e alterado na mesma gravação: dois pagamentos
    /// simultâneos não pagam a mesma dívida duas vezes (o segundo dá 409).
    /// </summary>
    public async Task<TransactionResponse> PayAsync(
        Guid cardId, Guid invoiceId, PayCardInvoiceRequest request, CancellationToken cancellationToken = default)
    {
        await payValidator.ValidateAndThrowAsync(request, cancellationToken);

        var card = await cards.FindAsync(cardId, cancellationToken);
        var statement = await StatementAsync(cardId, cancellationToken);
        var invoice = statement.Invoices.SingleOrDefault(i => i.Invoice.Id == invoiceId) ?? throw InvoiceNotFound();

        var payment = await transactions.PrepareCardPaymentAsync(card, invoice, request, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return TransactionResponse.From(payment);
    }

    private async Task<CardStatement> StatementAsync(Guid cardId, CancellationToken cancellationToken) =>
        await CardStatements.OfAsync(db, cardId, await InvoicesAsync(cardId, cancellationToken), cancellationToken);

    private Task<List<CardInvoice>> InvoicesAsync(Guid cardId, CancellationToken cancellationToken) =>
        db.CardInvoices.AsNoTracking().Where(i => i.CardId == cardId).ToListAsync(cancellationToken);

    private static NotFoundException InvoiceNotFound() => new("Fatura não encontrada.");
}
