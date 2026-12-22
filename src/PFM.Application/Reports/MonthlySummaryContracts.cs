namespace PFM.Application.Reports;

/// <summary>GET /reports/monthly-summary: ano e mês obrigatórios.</summary>
public sealed record MonthlySummaryQuery(int? Year, int? Month);

/// <summary>
/// Resumo financeiro de um mês (pela data do lançamento), consolidando todas as fontes do usuário.
/// Só receitas e despesas entram: transferência, ajuste e pagamento de fatura não são receita nem despesa. A compra no
/// cartão entra como despesa no mês da compra. Cancelados ficam de fora.
/// O estorno conta no mês da própria data, com efeito inverso; o original continua no mês dele.
/// </summary>
public sealed record MonthlySummaryResponse(
    MonthlySummaryPeriod Period,
    RealizedSummary Realized,
    PendingSummary Pending,
    CategorySummaryGroups Categories);

public sealed record MonthlySummaryPeriod(int Year, int Month);

/// <summary>Lançamentos confirmados. <see cref="Result"/> = receitas − despesas (não é o saldo das fontes).</summary>
public sealed record RealizedSummary(decimal Income, decimal Expenses, decimal Result);

/// <summary>Lançamentos previstos: aparecem à parte e não entram no realizado nem no resultado.</summary>
public sealed record PendingSummary(decimal Income, decimal Expenses);

/// <summary>Árvores de categorias de receita e de despesa, principais e subcategorias em ordem de nome.</summary>
public sealed record CategorySummaryGroups(IReadOnlyList<CategorySummary> Income, IReadOnlyList<CategorySummary> Expenses);

/// <summary>
/// Uma categoria no resumo, com o nome atual. "Direct" é o que foi lançado nela; "Total" soma as subcategorias.
/// Os totais gerais do resumo vêm só dos valores diretos: somar os "Total" de principais e subcategorias duplicaria.
/// </summary>
public sealed record CategorySummary(
    Guid CategoryId,
    string Name,
    Guid? ParentCategoryId,
    bool IsArchived,
    decimal RealizedDirectAmount,
    decimal RealizedTotalAmount,
    decimal PendingDirectAmount,
    decimal PendingTotalAmount,
    IReadOnlyList<CategorySummary> Children);
