using PFM.Application.Transactions;
using PFM.Domain.CreditCards;

namespace PFM.Application.CreditCards;

/// <summary>
/// Cartão como a API devolve. <see cref="UsedLimit"/> é o que ainda se deve (negativo quando há crédito);
/// <see cref="CurrentClosingDate"/> e <see cref="CurrentDueDate"/> são do ciclo de hoje.
/// </summary>
public sealed record CreditCardResponse(
    Guid Id,
    string Name,
    decimal Limit,
    decimal UsedLimit,
    decimal AvailableLimit,
    int ClosingDay,
    int DueDay,
    DateOnly CurrentClosingDate,
    DateOnly CurrentDueDate,
    DateTimeOffset? ArchivedAt,
    DateTimeOffset CreatedAt);

/// <summary>POST /credit-cards. Dias de 1 a 31 (o mês que não tem o dia usa o último).</summary>
public sealed record CreateCreditCardRequest(string? Name, decimal? Limit, int? ClosingDay, int? DueDay);

/// <summary>PATCH /credit-cards/{id}: só os campos enviados mudam. Os dias valem a partir do próximo ciclo.</summary>
public sealed record UpdateCreditCardRequest(string? Name, decimal? Limit, int? ClosingDay, int? DueDay);

/// <summary>Compra na listagem. <see cref="RefundedAmount"/> igual a <see cref="TotalAmount"/> = cancelada.</summary>
public sealed record CardPurchaseResponse(
    Guid Id,
    Guid CardId,
    string Description,
    decimal TotalAmount,
    decimal RefundedAmount,
    DateOnly Date,
    int InstallmentCount,
    Guid CategoryId,
    DateTimeOffset CreatedAt);

/// <summary>Compra com as parcelas, cada uma na sua fatura, e os estornos.</summary>
public sealed record CardPurchaseDetailResponse(
    CardPurchaseResponse Purchase,
    IReadOnlyList<PurchaseInstallmentResponse> Installments,
    IReadOnlyList<CardRefundResponse> Refunds);

public sealed record PurchaseInstallmentResponse(int Number, decimal Amount, Guid InvoiceId, DateOnly ClosingDate, DateOnly DueDate);

public sealed record CardRefundResponse(
    Guid Id, Guid PurchaseId, Guid InvoiceId, decimal Amount, DateOnly Date, string? Description, DateTimeOffset CreatedAt)
{
    public static CardRefundResponse From(CardRefund r) =>
        new(r.Id, r.PurchaseId, r.InvoiceId, r.Amount, r.Date, r.Description, r.CreatedAt);
}

/// <summary>POST /credit-cards/{id}/purchases. Sem <c>installments</c>, à vista. <c>totalAmount</c> é o valor da compra inteira.</summary>
public sealed record CreateCardPurchaseRequest(string? Description, decimal? TotalAmount, DateOnly? Date, Guid? CategoryId, int? Installments);

/// <summary>PATCH de compra: só descrição e categoria.</summary>
public sealed record UpdateCardPurchaseRequest(string? Description, Guid? CategoryId);

/// <summary>Estorno de compra. Sem valor, estorna tudo o que falta (cancelamento); sem data, hoje.</summary>
public sealed record RefundCardPurchaseRequest(decimal? Amount, DateOnly? Date, string? Description);

/// <summary>Compras do cartão no período (obrigatório, até 366 dias), da mais recente para a mais antiga.</summary>
public sealed record CardPurchaseQuery(DateOnly? From, DateOnly? To, int Page = 1, int PageSize = TransactionQuery.DefaultPageSize);

/// <summary>
/// Fatura. <see cref="TotalAmount"/> = parcelas − estornos − crédito da fatura anterior (negativo quando sobra
/// crédito); <see cref="RemainingAmount"/> = o que falta pagar; <see cref="CreditToNext"/> = o que passa para a próxima.
/// <see cref="Id"/> é nulo só na fatura do ciclo atual que ainda não foi gravada (nenhum movimento nela).
/// </summary>
public sealed record CardInvoiceResponse(
    Guid? Id,
    Guid CardId,
    DateOnly StartDate,
    DateOnly ClosingDate,
    DateOnly DueDate,
    CardInvoiceStatus Status,
    decimal InstallmentsAmount,
    decimal RefundsAmount,
    decimal CreditFromPrevious,
    decimal TotalAmount,
    decimal PaidAmount,
    decimal RemainingAmount,
    decimal CreditToNext)
{
    public static CardInvoiceResponse From(InvoiceAmounts a, DateOnly today, bool saved = true) =>
        new(saved ? a.Invoice.Id : null, a.Invoice.CardId, a.Invoice.StartDate, a.Invoice.ClosingDate, a.Invoice.DueDate,
            a.Invoice.StatusOn(today, a.Remaining), a.Entries.Installments, a.Entries.Refunds, a.CreditFromPrevious,
            a.Total, a.Entries.Payments, a.Remaining, a.CreditToNext);
}

/// <summary>Fatura com as parcelas, os estornos e os pagamentos (inclusive os estornados e os estornos deles).</summary>
public sealed record CardInvoiceDetailResponse(
    CardInvoiceResponse Invoice,
    IReadOnlyList<InvoiceInstallmentResponse> Installments,
    IReadOnlyList<CardRefundResponse> Refunds,
    IReadOnlyList<TransactionResponse> Payments);

public sealed record InvoiceInstallmentResponse(
    Guid PurchaseId, string Description, DateOnly PurchaseDate, Guid CategoryId, int Number, int InstallmentCount, decimal Amount);

/// <summary>POST de pagamento de fatura: total ou parcial, com a fonte escolhida. Sem data, hoje.</summary>
public sealed record PayCardInvoiceRequest(Guid? SourceId, decimal? Amount, DateOnly? Date, string? Description);
