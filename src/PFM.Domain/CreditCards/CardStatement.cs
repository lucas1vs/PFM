namespace PFM.Domain.CreditCards;

/// <summary>O que entrou em uma fatura: parcelas, estornos de compra e pagamentos (já sem os estornados).</summary>
public sealed record InvoiceEntries(CardInvoice Invoice, decimal Installments, decimal Refunds, decimal Payments);

/// <summary>
/// Valores de uma fatura. <see cref="Total"/> = parcelas − estornos − crédito que veio da fatura anterior (negativo
/// quando sobra crédito).
/// </summary>
public sealed record InvoiceAmounts(InvoiceEntries Entries, decimal CreditFromPrevious)
{
    public CardInvoice Invoice => Entries.Invoice;

    public decimal Total => Entries.Installments - Entries.Refunds - CreditFromPrevious;

    public decimal Remaining => Math.Max(0m, Total - Entries.Payments);

    public decimal CreditToNext => Math.Max(0m, Entries.Payments - Total);
}

/// <summary>
/// Faturas de um cartão, em ordem, com o crédito passando de uma para a outra. A dívida nunca passa: o que falta
/// pagar continua na própria fatura (decisão de 22/12).
/// </summary>
public sealed class CardStatement
{
    public CardStatement(IEnumerable<InvoiceEntries> entries)
    {
        var invoices = new List<InvoiceAmounts>();
        var credit = 0m;
        foreach (var entry in entries.OrderBy(e => e.Invoice.CycleMonth))
        {
            var amounts = new InvoiceAmounts(entry, credit);
            credit = amounts.CreditToNext;
            invoices.Add(amounts);
        }

        Invoices = invoices;
        UsedLimit = invoices.Sum(i => i.Entries.Installments - i.Entries.Refunds - i.Entries.Payments);
    }

    public IReadOnlyList<InvoiceAmounts> Invoices { get; }

    /// <summary>
    /// Limite ainda comprometido: todas as parcelas, inclusive as futuras, menos estornos e pagamentos. Negativo
    /// quando o cartão tem crédito.
    /// </summary>
    public decimal UsedLimit { get; }

    public decimal RemainingOf(Guid invoiceId) => Invoices.SingleOrDefault(i => i.Invoice.Id == invoiceId)?.Remaining ?? 0m;
}
