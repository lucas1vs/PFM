using Microsoft.EntityFrameworkCore;
using PFM.Application.Common.Persistence;
using PFM.Domain.CreditCards;
using PFM.Domain.Transactions;

namespace PFM.Application.CreditCards;

/// <summary>
/// Valores das faturas e limite utilizado, somados no banco por fatura (nada disso é armazenado). As regras do
/// crédito e do que falta pagar estão no domínio (<see cref="CardStatement"/>). O pagamento estornado se anula com o
/// estorno dele, que herda a fatura. Dados de outro usuário ficam de fora pelo filtro global.
/// </summary>
internal static class CardStatements
{
    /// <summary>Extrato de um cartão, a partir das faturas já carregadas dele.</summary>
    public static async Task<CardStatement> OfAsync(
        IAppDbContext db, Guid cardId, IReadOnlyCollection<CardInvoice> invoices, CancellationToken cancellationToken) =>
        (await ComputeAsync(db, cardId, invoices, cancellationToken)).GetValueOrDefault(cardId) ?? new CardStatement([]);

    /// <summary>Extrato de cada cartão com fatura; <paramref name="cardId"/> nulo = todos os cartões do usuário.</summary>
    public static async Task<Dictionary<Guid, CardStatement>> ComputeAsync(
        IAppDbContext db, Guid? cardId, IReadOnlyCollection<CardInvoice> invoices, CancellationToken cancellationToken)
    {
        var installments = await db.CardInstallments.AsNoTracking()
            .Where(i => cardId == null || i.CardId == cardId)
            .GroupBy(i => i.InvoiceId)
            .Select(g => new { g.Key, Total = g.Sum(i => i.Amount) })
            .ToDictionaryAsync(x => x.Key, x => x.Total, cancellationToken);

        var refunds = await db.CardRefunds.AsNoTracking()
            .Where(r => cardId == null || r.CardId == cardId)
            .GroupBy(r => r.InvoiceId)
            .Select(g => new { g.Key, Total = g.Sum(r => r.Amount) })
            .ToDictionaryAsync(x => x.Key, x => x.Total, cancellationToken);

        var payments = await db.Transactions.AsNoTracking()
            .Where(t => t.Type == TransactionType.CardPayment && t.Status == TransactionStatus.Confirmed && t.CardInvoiceId != null
                && (cardId == null || db.CardInvoices.Any(i => i.Id == t.CardInvoiceId && i.CardId == cardId)))
            .GroupBy(t => t.CardInvoiceId!.Value)
            .Select(g => new { g.Key, Total = g.Sum(t => t.ReversalOfId == null ? t.Amount : -t.Amount) })
            .ToDictionaryAsync(x => x.Key, x => x.Total, cancellationToken);

        return invoices.GroupBy(i => i.CardId).ToDictionary(card => card.Key, card => new CardStatement(card.Select(i =>
            new InvoiceEntries(i, installments.GetValueOrDefault(i.Id), refunds.GetValueOrDefault(i.Id), payments.GetValueOrDefault(i.Id)))));
    }

    /// <summary>
    /// Quanto se devia em cada cartão ao fim do dia: compras (inteiras, com as parcelas futuras) menos estornos e pagamentos
    /// até lá. É o <see cref="CardStatement.UsedLimit"/> naquela data; negativo é crédito. Cartão sem movimento não aparece.
    /// </summary>
    public static async Task<Dictionary<Guid, decimal>> DebtsAsync(IAppDbContext db, DateOnly until, CancellationToken cancellationToken)
    {
        var purchases = db.CardPurchases.AsNoTracking().Where(p => p.Date <= until)
            .Select(p => new { p.CardId, Amount = p.TotalAmount });
        var refunds = db.CardRefunds.AsNoTracking().Where(r => r.Date <= until)
            .Select(r => new { r.CardId, Amount = -r.Amount });
        var payments = db.Transactions.AsNoTracking()
            .Where(t => t.Type == TransactionType.CardPayment && t.Status == TransactionStatus.Confirmed && t.Date <= until)
            .Join(db.CardInvoices, t => t.CardInvoiceId, i => i.Id, (t, i) => new { i.CardId, Amount = t.ReversalOfId == null ? -t.Amount : t.Amount });

        return await purchases.Concat(refunds).Concat(payments)
            .GroupBy(m => m.CardId)
            .Select(g => new { g.Key, Total = g.Sum(m => m.Amount) })
            .ToDictionaryAsync(x => x.Key, x => x.Total, cancellationToken);
    }
}
