using PFM.Domain.Accounts;
using PFM.Domain.Budgets;

namespace PFM.Application.Budgets;

/// <summary>PUT /budgets/{month}: a distribuição inteira do mês. O que não vier na lista sai do orçamento.</summary>
public sealed record SetBudgetRequest(IReadOnlyList<BudgetLimitRequest>? Items);

/// <summary>Limite de uma categoria: <c>percent</c> da renda ou <c>amount</c> fixo, um dos dois.</summary>
public sealed record BudgetLimitRequest(Guid? CategoryId, decimal? Percent, decimal? Amount);

/// <summary>POST /budgets/{month}/copy. Sem <c>from</c>, copia do mês anterior.</summary>
public sealed record CopyBudgetRequest(string? From);

/// <summary>
/// Orçamento de um mês com o realizado. Fechado, renda e limites são os congelados no fechamento; o realizado continua
/// vindo dos lançamentos.
/// </summary>
public sealed record BudgetResponse(
    string Month,
    bool IsClosed,
    DateTimeOffset? ClosedAt,
    BudgetIncome Income,
    BudgetTotals Totals,
    IReadOnlyList<BudgetItemResponse> Items);

/// <summary>
/// De onde vem a renda. <c>Considered</c> é a usada nos percentuais: a congelada no fechamento, a fixada ou, sem nenhuma
/// delas, a <c>Confirmed</c>. <c>IsFixed</c> e <c>FixedAt</c> dizem se ela está congelada e desde quando: no mês fechado, desde
/// o fechamento, mesmo que o usuário a tenha fixado antes. <c>Confirmed</c> são as receitas confirmadas no mês, já com os estornos, sem os benefícios
/// (<c>Benefits</c>: VR, VA e VT). <c>Sources</c> detalha as duas, fonte a fonte.
/// </summary>
public sealed record BudgetIncome(
    decimal Considered, bool IsFixed, DateTimeOffset? FixedAt, decimal Confirmed, decimal Benefits, IReadOnlyList<BudgetIncomeSource> Sources);

public sealed record BudgetIncomeSource(Guid SourceId, string Name, FinancialSourceType Type, bool IsBenefit, decimal Amount);

/// <summary>
/// <c>RealizedWithoutBudget</c>: despesas do mês em categorias sem limite. <c>Realized</c> + <c>RealizedWithoutBudget</c> é a
/// despesa realizada do resumo mensal.
/// </summary>
public sealed record BudgetTotals(
    decimal AllocatedPercent, decimal UnallocatedPercent, decimal Planned, decimal Realized, decimal RealizedWithoutBudget);

/// <summary>
/// <c>Realized</c> inclui <c>RealizedWithBenefits</c>, a parte paga com VR, VA e VT. <c>Pending</c> (lançamentos previstos) e
/// <c>InstallmentsDue</c> (parcelas em aberto que vencem no mês) são à parte e não consomem o limite. A categoria principal
/// inclui as subcategorias.
/// </summary>
public sealed record BudgetItemResponse(
    Guid CategoryId,
    string Name,
    Guid? ParentCategoryId,
    decimal? Percent,
    decimal? FixedAmount,
    decimal Limit,
    decimal Realized,
    decimal RealizedWithBenefits,
    decimal Remaining,
    decimal? ConsumedPercent,
    BudgetStatus Status,
    decimal Pending,
    decimal InstallmentsDue);

/// <summary>Cópia de um mês: categorias arquivadas não são levadas e vêm em <c>SkippedCategories</c>.</summary>
public sealed record CopyBudgetResponse(BudgetResponse Budget, IReadOnlyList<string> SkippedCategories);

/// <summary>Um fechamento do histórico, com o que ele congelou. Em vigor se <c>ReopenedAt</c> é <c>null</c>.</summary>
public sealed record BudgetClosureResponse(
    DateTimeOffset ClosedAt, DateTimeOffset? ReopenedAt, decimal Income, IReadOnlyList<BudgetClosureItemResponse> Items);

public sealed record BudgetClosureItemResponse(Guid CategoryId, string Name, decimal? Percent, decimal? FixedAmount, decimal Limit);
