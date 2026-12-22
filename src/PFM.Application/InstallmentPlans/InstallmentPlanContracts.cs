using PFM.Domain.InstallmentPlans;

namespace PFM.Application.InstallmentPlans;

/// <summary>
/// POST /installment-plans. <c>paidInstallments</c>: quantas das primeiras parcelas já estavam pagas antes do PFM (sem
/// lançamento e sem efeito em saldo ou despesa).
/// </summary>
public sealed record CreateInstallmentPlanRequest(
    string? Description,
    decimal? TotalAmount,
    int? Installments,
    DateOnly? FirstDueDate,
    Guid? CategoryId,
    Guid? SourceId,
    int? PaidInstallments,
    string? Notes);

/// <summary>PATCH /installment-plans/{id}: só os campos enviados mudam (<c>notes: ""</c> apaga). Fonte e categoria valem para os próximos pagamentos.</summary>
public sealed record UpdateInstallmentPlanRequest(string? Description, string? Notes, Guid? CategoryId, Guid? SourceId);

/// <summary>PATCH /installment-plans/{id}/installments: valor e/ou vencimento de parcelas em aberto. Ou todas mudam, ou nenhuma.</summary>
public sealed record ChangeInstallmentsRequest(IReadOnlyList<InstallmentChangeRequest>? Installments);

public sealed record InstallmentChangeRequest(int? Number, decimal? Amount, DateOnly? DueDate);

/// <summary>Pagamento integral de uma parcela. Sem fonte, usa a do compromisso; sem data, hoje.</summary>
public sealed record PayInstallmentRequest(Guid? SourceId, DateOnly? Date, string? Description);

/// <summary>Quitação de tudo o que está em aberto. <c>amount</c> é o valor realmente pago; sem ele, o restante inteiro.</summary>
public sealed record PayOffPlanRequest(decimal? Amount, Guid? SourceId, DateOnly? Date, string? Description);

/// <summary>
/// Valores de um compromisso: <c>Total</c> (atual) = <c>Settled</c> + <c>PaidBeforeTracking</c> + <c>Remaining</c>. O que
/// saiu das fontes foi <c>Settled</c> − <c>Discount</c>.
/// </summary>
public sealed record PlanAmounts(
    decimal Original, decimal Total, decimal Settled, decimal Discount, decimal PaidBeforeTracking, decimal Remaining);

public sealed record InstallmentPlanResponse(
    Guid Id,
    string Description,
    string? Notes,
    InstallmentPlanStatus Status,
    PlanAmounts Amounts,
    int InstallmentCount,
    int OpenInstallments,
    int OverdueInstallments,
    DateOnly? NextDueDate,
    Guid CategoryId,
    Guid SourceId,
    DateTimeOffset CreatedAt)
{
    internal static InstallmentPlanResponse From(PlanStatement s, DateOnly today) => new(
        s.Plan.Id, s.Plan.Description, s.Plan.Notes, s.Status,
        new PlanAmounts(s.Plan.OriginalAmount, s.Total, s.Settled, s.Discount, s.PaidBeforeTracking, s.Remaining),
        s.Plan.InstallmentCount, s.Open.Count(), s.Open.Count(i => i.DueDate < today),
        s.Open.Select(i => (DateOnly?)i.DueDate).Min(), s.Plan.CategoryId, s.Plan.SourceId, s.Plan.CreatedAt);
}

/// <summary><c>TransactionId</c>: o lançamento que pagou a parcela; <c>null</c> se não foi paga pelo PFM.</summary>
public sealed record PlanInstallmentResponse(
    int Number,
    decimal Amount,
    DateOnly DueDate,
    InstallmentStatus Status,
    bool PaidBeforeTracking,
    Guid? TransactionId,
    DateOnly? PaidOn,
    DateTimeOffset? CanceledAt)
{
    internal static PlanInstallmentResponse From(PlanStatement s, PlanInstallment i, DateOnly today) => new(
        i.Number, i.Amount, i.DueDate, s.StatusOf(i, today), i.PaidBeforeTracking,
        s.PaymentOf(i)?.TransactionId, s.PaymentOf(i)?.Date, i.CanceledAt);
}

/// <summary>
/// Um pagamento, inclusive os estornados (<c>ReversedAt</c>). Para estornar, use <c>POST /transactions/{id}/reverse</c>:
/// só as parcelas listadas aqui voltam a ficar em aberto.
/// </summary>
public sealed record PlanPaymentResponse(
    Guid TransactionId, DateOnly Date, decimal Amount, decimal Discount, bool IsPayoff, IReadOnlyList<int> Installments, DateTimeOffset? ReversedAt);

public sealed record InstallmentChangeResponse(
    int Number, decimal PreviousAmount, decimal NewAmount, DateOnly PreviousDueDate, DateOnly NewDueDate, DateTimeOffset ChangedAt);

public sealed record InstallmentPlanDetailResponse(
    InstallmentPlanResponse Plan,
    IReadOnlyList<PlanInstallmentResponse> Installments,
    IReadOnlyList<PlanPaymentResponse> Payments,
    IReadOnlyList<InstallmentChangeResponse> Changes);

/// <summary>Resultado de uma operação nas parcelas: quais foram afetadas e como o compromisso ficou.</summary>
public sealed record PlanOperationResponse(IReadOnlyList<int> AffectedInstallments, Guid? TransactionId, InstallmentPlanDetailResponse Plan);

/// <summary>
/// Visão geral dos compromissos. São três medidas diferentes, que não se somam: o compromisso total, o que vence no mês
/// e a despesa já paga no mês.
/// </summary>
public sealed record InstallmentSummaryResponse(
    int ActivePlans,
    int ClosedPlans,
    decimal Total,
    decimal Settled,
    decimal Discount,
    decimal PaidBeforeTracking,
    decimal Remaining,
    int OpenInstallments,
    InstallmentMonth Month,
    decimal OverdueAmount,
    IReadOnlyList<DueInstallment> Overdue,
    IReadOnlyList<DueInstallment> Upcoming);

/// <summary>
/// O mês: <c>Due</c> é o que vence nele (pago pelo PFM ou não), <c>DueOpen</c> é a parte ainda em aberto, e <c>Paid</c> é
/// a despesa dos pagamentos feitos nele, de qualquer vencimento, menos os estornos do mês.
/// </summary>
public sealed record InstallmentMonth(string Month, decimal Due, decimal DueOpen, decimal Paid);

public sealed record DueInstallment(Guid PlanId, string Description, int Number, int InstallmentCount, decimal Amount, DateOnly DueDate);
