using PFM.Domain.Recurrences;
using PFM.Domain.SavingsBoxes;
using PFM.Domain.Transactions;

namespace PFM.Application.SavingsBoxes;

/// <summary>
/// POST /savings-boxes. Com <c>linkedSourceId</c>, a caixinha é integrada a essa conta bancária; sem ele, independente. Com saldo inicial, a
/// origem do dinheiro é obrigatória, para ele não ser contado duas vezes: <c>initialBalanceSourceId</c> (sai dessa fonte;
/// na integrada, o padrão é a vinculada) ou <c>initialBalanceOutsideSources: true</c> (não está em nenhuma fonte do PFM).
/// </summary>
public sealed record CreateSavingsBoxRequest(
    string? Name,
    string? Purpose,
    decimal? TargetAmount,
    DateOnly? Deadline,
    Guid? LinkedSourceId,
    decimal? InitialBalance,
    Guid? InitialBalanceSourceId,
    bool? InitialBalanceOutsideSources,
    DateOnly? InitialBalanceDate);

/// <summary>
/// PATCH /savings-boxes/{id}: só os campos enviados mudam (<c>purpose: ""</c> apaga; <c>removeTarget</c> e
/// <c>removeDeadline</c> tiram a meta e o prazo). O saldo e o vínculo não mudam por aqui.
/// </summary>
public sealed record UpdateSavingsBoxRequest(
    string? Name, string? Purpose, decimal? TargetAmount, bool? RemoveTarget, DateOnly? Deadline, bool? RemoveDeadline);

/// <summary>Depósito. <c>sourceId</c> é obrigatório na independente; na integrada, é a fonte vinculada. Sem data, hoje.</summary>
public sealed record DepositRequest(decimal? Amount, Guid? SourceId, DateOnly? Date, string? Description);

/// <summary>Retirada. Sem <c>amount</c>, retira tudo. A fonte segue a regra do depósito. Sem data, hoje.</summary>
public sealed record WithdrawRequest(decimal? Amount, Guid? SourceId, DateOnly? Date, string? Description);

/// <summary>Transferência para outra caixinha. Sem <c>amount</c>, transfere tudo. Sem data, hoje.</summary>
public sealed record TransferToBoxRequest(Guid? DestinationBoxId, decimal? Amount, DateOnly? Date, string? Description);

/// <summary>Depósito recorrente. Cada data vira um depósito previsto, que só move dinheiro quando é confirmado.</summary>
public sealed record CreateRecurringDepositRequest(
    decimal? Amount, string? Description, Guid? SourceId, RecurrenceFrequency? Frequency, DateOnly? StartDate, DateOnly? EndDate);

/// <summary>Filtros do histórico: período opcional, por página.</summary>
public sealed record SavingsMovementQuery(
    DateOnly? From, DateOnly? To, int Page = 1, int PageSize = Transactions.TransactionQuery.DefaultPageSize);

/// <summary>Meta: quanto já foi juntado, em percentual (arredondado para baixo; pode passar de 100), e quanto falta.</summary>
public sealed record SavingsGoal(decimal TargetAmount, decimal Percent, decimal Remaining, bool IsReached)
{
    internal static SavingsGoal? From(decimal? target, decimal balance) => target is not decimal amount ? null
        : new(amount, decimal.Floor(balance / amount * 10_000m) / 100m, Math.Max(0m, amount - balance), balance >= amount);
}

/// <summary>Caixinha como a API devolve. <c>Balance</c> é a soma dos lançamentos confirmados; <c>Goal</c> só com meta.</summary>
public sealed record SavingsBoxResponse(
    Guid Id,
    string Name,
    string? Purpose,
    Guid? LinkedSourceId,
    decimal Balance,
    SavingsGoal? Goal,
    DateOnly? Deadline,
    bool IsClosed,
    DateTimeOffset? ClosedAt,
    DateTimeOffset CreatedAt)
{
    internal static SavingsBoxResponse From(SavingsBox box, Domain.Accounts.FinancialSource account, decimal balance) => new(
        box.Id, account.Name, box.Purpose, box.LinkedSourceId, balance, SavingsGoal.From(box.TargetAmount, balance),
        box.Deadline, account.IsArchived, account.ArchivedAt, box.CreatedAt);
}

/// <summary>Um encerramento do histórico. Em vigor se <c>ReopenedAt</c> é <c>null</c>.</summary>
public sealed record SavingsBoxClosureResponse(DateTimeOffset ClosedAt, DateTimeOffset? ReopenedAt);

/// <summary>Resultado de uma movimentação: o lançamento criado e como a caixinha ficou (na transferência, também a de destino).</summary>
public sealed record SavingsOperationResponse(Guid TransactionId, SavingsBoxResponse Box, SavingsBoxResponse? DestinationBox);

public enum SavingsMovementKind
{
    /// <summary>Saldo inicial.</summary>
    Opening,
    Deposit,
    Withdrawal,
    TransferIn,
    TransferOut,
}

/// <summary>
/// Uma linha do histórico. <c>Amount</c> tem sinal: positivo entra na caixinha, negativo sai. No estorno
/// (<c>ReversalOfId</c>), o tipo é o do lançamento original, e o sinal, o contrário. Só o confirmado conta no saldo.
/// <c>Counterpart</c> é a fonte ou caixinha do outro lado; <c>null</c> no saldo inicial de fora do PFM.
/// </summary>
public sealed record SavingsMovementResponse(
    Guid TransactionId,
    SavingsMovementKind Kind,
    TransactionStatus Status,
    decimal Amount,
    DateOnly Date,
    string? Description,
    SavingsCounterpart? Counterpart,
    Guid? ReversalOfId,
    DateTimeOffset? ReversedAt,
    DateTimeOffset CreatedAt);

public sealed record SavingsCounterpart(Guid Id, string Name, bool IsSavingsBox);
