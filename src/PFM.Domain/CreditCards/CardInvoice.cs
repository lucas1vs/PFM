using PFM.Domain.Common;

namespace PFM.Domain.CreditCards;

/// <summary>
/// Fatura de um ciclo do cartão. Guarda só as próprias datas, para que mudar os dias do cartão não altere faturas
/// passadas; valores e situação são calculados (<see cref="CardStatement"/>). Criada sob demanda pelo
/// <see cref="BillingCalendar"/>.
/// </summary>
public sealed class CardInvoice : Entity, IUserOwned
{
    public Guid UserId { get; private set; }

    Guid? IUserOwned.UserId => UserId;

    public Guid CardId { get; private set; }

    /// <summary>Dia 1º do mês em que a fatura fecha: identifica o ciclo.</summary>
    public DateOnly CycleMonth { get; private set; }

    /// <summary>Primeiro dia do ciclo: o fechamento da fatura anterior.</summary>
    public DateOnly StartDate { get; private set; }

    /// <summary>Dia do fechamento. O ciclo recebe compras até a véspera.</summary>
    public DateOnly ClosingDate { get; private set; }

    public DateOnly DueDate { get; private set; }

    /// <summary>Usado pelo EF Core.</summary>
    private CardInvoice()
    {
    }

    internal CardInvoice(CreditCard card, DateOnly cycleMonth, DateOnly startDate, DateTimeOffset createdAt)
        : base(createdAt)
    {
        UserId = card.UserId;
        CardId = card.Id;
        CycleMonth = cycleMonth;
        Schedule(card, startDate);
    }

    internal void Schedule(CreditCard card, DateOnly startDate)
    {
        StartDate = startDate;
        ClosingDate = BillingCycle.ClosingDate(CycleMonth, card.ClosingDay);
        DueDate = BillingCycle.DueDate(CycleMonth, card.ClosingDay, card.DueDay);
    }

    public CardInvoiceStatus StatusOn(DateOnly today, decimal remaining)
    {
        if (today < StartDate)
        {
            return CardInvoiceStatus.Upcoming;
        }

        if (today < ClosingDate)
        {
            return CardInvoiceStatus.Open;
        }

        if (remaining <= 0m)
        {
            return CardInvoiceStatus.Paid;
        }

        return today > DueDate ? CardInvoiceStatus.Overdue : CardInvoiceStatus.Closed;
    }

    /// <summary>Pagamento total ou parcial, nunca acima do que falta e nunca de um ciclo que ainda não começou.</summary>
    internal void EnsureCanReceivePayment(decimal amount, decimal remaining, DateOnly date, DateOnly today)
    {
        if (today < StartDate)
        {
            throw new DomainException("Fatura futura ainda não pode ser paga.");
        }

        if (date > today)
        {
            throw new DomainException("A data do pagamento não pode ser futura.");
        }

        if (date < StartDate)
        {
            throw new DomainException("A data do pagamento não pode ser anterior ao início da fatura.");
        }

        if (remaining <= 0m)
        {
            throw new DomainException("A fatura não tem valor a pagar.");
        }

        if (amount > remaining)
        {
            throw new DomainException("O pagamento não pode passar do valor que falta pagar na fatura.");
        }
    }
}
