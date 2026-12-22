using PFM.Application.Transactions;
using PFM.Domain.Recurrences;
using PFM.Domain.Transactions;

namespace PFM.Application.Recurrences;

/// <summary>Recorrência como a API devolve. No depósito em caixinha (<c>Transfer</c>), <c>CategoryId</c> é <c>null</c> e <c>SavingsBoxId</c> diz qual.</summary>
public sealed record RecurrenceResponse(
    Guid Id,
    TransactionType Type,
    string? Description,
    decimal Amount,
    Guid SourceId,
    Guid? CategoryId,
    RecurrenceFrequency Frequency,
    DateOnly StartDate,
    DateOnly? EndDate,
    RecurrenceStatus Status,
    DateOnly? GeneratedThrough,
    DateTimeOffset CreatedAt,
    DateTimeOffset? UpdatedAt,
    DateTimeOffset? PausedAt,
    DateTimeOffset? EndedAt,
    Guid? SavingsBoxId)
{
    public static RecurrenceResponse From(Recurrence r) =>
        new(r.Id, r.Type, r.Description, r.Amount, r.SourceId, r.CategoryId, r.Frequency, r.StartDate, r.EndDate,
            r.Status, r.GeneratedThrough, r.CreatedAt, r.UpdatedAt, r.PausedAt, r.EndedAt, r.SavingsBoxId);
}

/// <summary>
/// Ocorrência como a API devolve: a data programada (fixa) e o lançamento gerado, com a situação financeira
/// dele (previsto, confirmado, cancelado). <c>Transaction</c> é <c>null</c> numa data ignorada antes de ser gerada.
/// </summary>
public sealed record OccurrenceResponse(
    Guid Id,
    Guid RecurrenceId,
    DateOnly ScheduledDate,
    DateTimeOffset? SkippedAt,
    TransactionResponse? Transaction);

/// <summary>POST /recurrences. Só receita ou despesa. Sem <c>endDate</c>, não tem fim.</summary>
public sealed record CreateRecurrenceRequest(
    TransactionType? Type,
    decimal? Amount,
    string? Description,
    Guid? SourceId,
    Guid? CategoryId,
    RecurrenceFrequency? Frequency,
    DateOnly? StartDate,
    DateOnly? EndDate);

/// <summary>
/// PATCH /recurrences/{id}: só os campos enviados mudam (<c>null</c> = manter; descrição <c>""</c> = apagar;
/// <c>removeEndDate</c> = tirar a data final). Mudar a frequência ou a data inicial exige uma nova data inicial a
/// partir de hoje. As previstas já geradas só mudam com <c>applyToPending: true</c>.
/// </summary>
public sealed record UpdateRecurrenceRequest(
    decimal? Amount,
    string? Description,
    Guid? SourceId,
    Guid? CategoryId,
    RecurrenceFrequency? Frequency,
    DateOnly? StartDate,
    DateOnly? EndDate,
    bool? RemoveEndDate,
    bool? ApplyToPending);

/// <summary>Corpo opcional de pausar e encerrar: <c>cancelPending: true</c> cancela as previstas elegíveis.</summary>
public sealed record RecurrenceStopRequest(bool? CancelPending);

/// <summary>POST /recurrences/{id}/skips: ignora uma data futura da regra, antes de ela ser gerada.</summary>
public sealed record SkipDateRequest(DateOnly? Date);

/// <summary>PATCH de uma ocorrência: o mesmo PATCH do lançamento gerado (antecipar ou adiar = mudar <c>date</c>).</summary>
public sealed record UpdateOccurrenceRequest(
    decimal? Amount,
    DateOnly? Date,
    string? Description,
    Guid? SourceId,
    Guid? CategoryId);

/// <summary>Resultado do POST /recurrences/generate.</summary>
public sealed record GenerationResponse(int Generated, IReadOnlyList<BlockedRecurrence> Blocked);

/// <summary>Recorrência que não gerou porque a fonte ou a categoria está arquivada (nada é pausado sozinho).</summary>
public sealed record BlockedRecurrence(Guid Id, string? Description, string Reason);
