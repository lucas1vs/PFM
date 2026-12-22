namespace PFM.Domain.CreditCards;

/// <summary>Situação da fatura, calculada pelas datas e pelo que falta pagar. Não é armazenada.</summary>
public enum CardInvoiceStatus
{
    /// <summary>O ciclo ainda não começou (só tem parcelas futuras). Não aceita pagamento.</summary>
    Upcoming = 1,

    /// <summary>Ciclo atual: ainda recebe compras. Aceita pagamento antecipado.</summary>
    Open = 2,

    /// <summary>Fechou, ainda há o que pagar e o vencimento não passou.</summary>
    Closed = 3,

    /// <summary>O vencimento passou e ainda há o que pagar.</summary>
    Overdue = 4,

    /// <summary>Fechou e não há nada a pagar.</summary>
    Paid = 5,
}
