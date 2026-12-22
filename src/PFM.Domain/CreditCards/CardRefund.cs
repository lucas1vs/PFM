using PFM.Domain.Common;

namespace PFM.Domain.CreditCards;

/// <summary>
/// Estorno (total ou parcial) de uma compra: crédito na fatura da data dele, e despesa a menos no mês dessa data, na
/// categoria da compra. Imutável.
/// </summary>
public sealed class CardRefund : Entity, IUserOwned
{
    public Guid UserId { get; private set; }

    Guid? IUserOwned.UserId => UserId;

    /// <summary>Repetido da compra e da fatura para o banco garantir que as duas são do mesmo cartão.</summary>
    public Guid CardId { get; private set; }

    public Guid PurchaseId { get; private set; }

    public Guid InvoiceId { get; private set; }

    public decimal Amount { get; private set; }

    public DateOnly Date { get; private set; }

    public string? Description { get; private set; }

    /// <summary>Usado pelo EF Core.</summary>
    private CardRefund()
    {
    }

    internal CardRefund(CardPurchase purchase, CardInvoice invoice, decimal amount, DateOnly date, string? description, DateTimeOffset createdAt)
        : base(createdAt)
    {
        UserId = purchase.UserId;
        CardId = purchase.CardId;
        PurchaseId = purchase.Id;
        InvoiceId = invoice.Id;
        Amount = amount;
        Date = date;
        Description = description;
    }
}
