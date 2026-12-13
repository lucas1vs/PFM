using PFM.Domain.Accounts;

namespace PFM.Application.FinancialSources;

/// <summary>
/// Fonte financeira como a API devolve. <see cref="Balance"/> é o saldo atual: soma dos lançamentos confirmados
/// (previstos e cancelados não entram). Pode ser negativo.
/// </summary>
public sealed record FinancialSourceResponse(
    Guid Id,
    string Name,
    FinancialSourceType Type,
    bool IsArchived,
    DateTimeOffset? ArchivedAt,
    DateTimeOffset CreatedAt,
    decimal Balance)
{
    public static FinancialSourceResponse From(FinancialSource source, decimal balance) =>
        new(source.Id, source.Name, source.Type, source.IsArchived, source.ArchivedAt, source.CreatedAt, balance);
}

/// <summary>GET /financial-sources/{id}/balance: saldo ao fim do dia <see cref="Date"/> (lançamentos confirmados até essa data).</summary>
public sealed record FinancialSourceBalanceResponse(Guid SourceId, DateOnly Date, decimal Balance);

/// <summary>POST /financial-sources. O tipo é obrigatório e não muda depois.</summary>
public sealed record CreateFinancialSourceRequest(string? Name, FinancialSourceType? Type);

/// <summary>PATCH /financial-sources/{id}: só o nome pode mudar.</summary>
public sealed record RenameFinancialSourceRequest(string? Name);
