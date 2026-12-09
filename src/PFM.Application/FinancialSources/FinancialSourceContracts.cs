using PFM.Domain.Accounts;

namespace PFM.Application.FinancialSources;

/// <summary>Fonte financeira como a API devolve.</summary>
public sealed record FinancialSourceResponse(
    Guid Id,
    string Name,
    FinancialSourceType Type,
    bool IsArchived,
    DateTimeOffset? ArchivedAt,
    DateTimeOffset CreatedAt)
{
    public static FinancialSourceResponse From(FinancialSource source) =>
        new(source.Id, source.Name, source.Type, source.IsArchived, source.ArchivedAt, source.CreatedAt);
}

/// <summary>POST /financial-sources. O tipo é obrigatório e não muda depois.</summary>
public sealed record CreateFinancialSourceRequest(string? Name, FinancialSourceType? Type);

/// <summary>PATCH /financial-sources/{id}: só o nome pode mudar.</summary>
public sealed record RenameFinancialSourceRequest(string? Name);
