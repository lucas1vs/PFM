using PFM.Domain.Common;

namespace PFM.Domain.CreditCards;

/// <summary>Parcela de uma compra, cobrada em uma fatura. Imutável.</summary>
public sealed class CardInstallment : Entity, IUserOwned
{
    public Guid UserId { get; private set; }

    Guid? IUserOwned.UserId => UserId;

    /// <summary>Repetido da compra e da fatura para o banco garantir que as duas são do mesmo cartão.</summary>
    public Guid CardId { get; private set; }

    public Guid PurchaseId { get; private set; }

    public Guid InvoiceId { get; private set; }

    /// <summary>1 a <see cref="CardPurchase.InstallmentCount"/>.</summary>
    public int Number { get; private set; }

    public decimal Amount { get; private set; }

    /// <summary>Usado pelo EF Core.</summary>
    private CardInstallment()
    {
    }

    internal CardInstallment(CardPurchase purchase, CardInvoice invoice, int number, decimal amount, DateTimeOffset createdAt)
        : base(createdAt)
    {
        UserId = purchase.UserId;
        CardId = purchase.CardId;
        PurchaseId = purchase.Id;
        InvoiceId = invoice.Id;
        Number = number;
        Amount = amount;
    }
}
