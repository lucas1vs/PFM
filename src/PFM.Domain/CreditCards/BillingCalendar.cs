using PFM.Domain.Common;

namespace PFM.Domain.CreditCards;

/// <summary>
/// Ciclos de um cartão: diz em qual fatura cai uma data e cria a fatura que ainda não existe. A fatura existente
/// vale pelas próprias datas; a que falta é calculada pelos dias atuais do cartão. Precisa receber todas as faturas
/// do cartão.
/// </summary>
public sealed class BillingCalendar
{
    private readonly CreditCard _card;
    private readonly Dictionary<DateOnly, CardInvoice> _invoices;
    private readonly List<CardInvoice> _created = [];
    private readonly DateTimeOffset _now;

    public BillingCalendar(CreditCard card, IEnumerable<CardInvoice> invoices, DateTimeOffset now)
    {
        _card = card;
        _now = now;
        _invoices = invoices.ToDictionary(i => i.CardId == card.Id
            ? i.CycleMonth
            : throw new DomainException("A fatura não é deste cartão."));
    }

    /// <summary>Faturas criadas por esta instância, para gravar junto com a operação.</summary>
    public IReadOnlyList<CardInvoice> Created => _created;

    /// <summary>
    /// Ciclo de uma data: o do primeiro fechamento depois dela. No dia do fechamento, já é o ciclo seguinte
    /// (decisão de 22/12).
    /// </summary>
    public DateOnly CycleMonthOf(DateOnly date)
    {
        var month = BillingCycle.MonthOf(date);
        return ClosingOf(month) > date ? month : month.AddMonths(1);
    }

    public CardInvoice InvoiceFor(DateOnly date) => InvoiceOf(CycleMonthOf(date));

    public CardInvoice InvoiceOf(DateOnly cycleMonth)
    {
        if (_invoices.TryGetValue(cycleMonth, out var existing))
        {
            return existing;
        }

        var invoice = new CardInvoice(_card, cycleMonth, ClosingOf(cycleMonth.AddMonths(-1)), _now);
        _invoices.Add(cycleMonth, invoice);
        _created.Add(invoice);
        return invoice;
    }

    /// <summary>Fechamento e vencimento do ciclo atual, sem criar a fatura.</summary>
    public (DateOnly Closing, DateOnly Due) CurrentDates(DateOnly today)
    {
        var month = CycleMonthOf(today);
        return _invoices.TryGetValue(month, out var invoice)
            ? (invoice.ClosingDate, invoice.DueDate)
            : (ClosingOf(month), BillingCycle.DueDate(month, _card.ClosingDay, _card.DueDay));
    }

    /// <summary>
    /// Muda os dias a partir do próximo ciclo (decisão de 22/12). Antes, cria com os dias antigos as faturas que
    /// faltam desde o limite de data retroativa até o ciclo atual: assim, uma operação antiga registrada depois
    /// continua caindo na fatura certa. As futuras já existentes recebem os dias novos.
    /// </summary>
    public void ChangeDays(int closingDay, int dueDay, DateOnly today)
    {
        if (closingDay == _card.ClosingDay && dueDay == _card.DueDay)
        {
            return;
        }

        var current = CycleMonthOf(today);
        for (var month = BillingCycle.MonthOf(CardPurchase.OldestDate(today)); month <= current; month = month.AddMonths(1))
        {
            InvoiceOf(month);
        }

        _card.ChangeDays(closingDay, dueDay);
        foreach (var invoice in _invoices.Values.Where(i => i.CycleMonth > current).OrderBy(i => i.CycleMonth))
        {
            invoice.Schedule(_card, ClosingOf(invoice.CycleMonth.AddMonths(-1)));
        }
    }

    private DateOnly ClosingOf(DateOnly cycleMonth) => _invoices.TryGetValue(cycleMonth, out var invoice)
        ? invoice.ClosingDate
        : BillingCycle.ClosingDate(cycleMonth, _card.ClosingDay);
}
