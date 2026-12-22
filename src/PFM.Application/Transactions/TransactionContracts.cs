using PFM.Domain.Transactions;

namespace PFM.Application.Transactions;

/// <summary>Lançamento como a API devolve. <see cref="CardInvoiceId"/> só no pagamento de fatura (e no estorno dele).</summary>
public sealed record TransactionResponse(
    Guid Id,
    TransactionType Type,
    TransactionStatus Status,
    decimal Amount,
    DateOnly Date,
    string? Description,
    Guid SourceId,
    Guid? DestinationSourceId,
    Guid? CategoryId,
    DateTimeOffset? ConfirmedAt,
    DateTimeOffset? CanceledAt,
    Guid? ReversalOfId,
    DateTimeOffset? ReversedAt,
    DateTimeOffset CreatedAt,
    Guid? CardInvoiceId)
{
    public static TransactionResponse From(Transaction t) =>
        new(t.Id, t.Type, t.Status, t.Amount, t.Date, t.Description, t.SourceId, t.DestinationSourceId, t.CategoryId,
            t.ConfirmedAt, t.CanceledAt, t.ReversalOfId, t.ReversedAt, t.CreatedAt, t.CardInvoiceId);
}

/// <summary>Página de resultados: <see cref="TotalCount"/> é o total que atende aos filtros.</summary>
public sealed record PagedResponse<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalCount);

/// <summary>
/// POST /transactions. Receita e despesa: <c>categoryId</c> obrigatório. Transferência: <c>destinationSourceId</c>
/// obrigatório. Ajuste: valor pode ser negativo. Sem <c>pending</c> (ou <c>false</c>), nasce confirmado.
/// </summary>
public sealed record CreateTransactionRequest(
    TransactionType? Type,
    decimal? Amount,
    DateOnly? Date,
    string? Description,
    Guid? SourceId,
    Guid? DestinationSourceId,
    Guid? CategoryId,
    bool? Pending);

/// <summary>
/// PATCH /transactions/{id}: só os campos enviados mudam (<c>null</c> = manter; descrição <c>""</c> = apagar).
/// Previsto: valor, data, descrição, fontes e categoria. Confirmado: só descrição e categoria.
/// </summary>
public sealed record UpdateTransactionRequest(
    decimal? Amount,
    DateOnly? Date,
    string? Description,
    Guid? SourceId,
    Guid? DestinationSourceId,
    Guid? CategoryId);

/// <summary>POST /transactions/{id}/reverse. Sem data, o estorno é de hoje (horário de Brasília).</summary>
public sealed record ReverseTransactionRequest(DateOnly? Date, string? Description);

/// <summary>Filtros da listagem (GET /transactions). Período obrigatório, de até 366 dias.</summary>
public sealed record TransactionQuery(
    DateOnly? From,
    DateOnly? To,
    Guid? SourceId,
    Guid? CategoryId,
    TransactionType? Type,
    TransactionStatus? Status,
    int Page = 1,
    int PageSize = TransactionQuery.DefaultPageSize)
{
    public const int DefaultPageSize = 50;
    public const int MaxPageSize = 100;
    public const int MaxPeriodDays = 366;
}
