namespace PFM.Application.Reports;

/// <summary>
/// GET /reports/expenses. O período é <c>months</c> (os últimos N, até o mês atual) ou <c>from</c> e <c>to</c>
/// (<c>AAAA-MM</c>, inclusive). Com <c>categoryId</c>, só essa categoria (a principal inclui as subcategorias).
/// </summary>
public sealed record ExpenseHistoryQuery(int? Months, string? From, string? To, Guid? CategoryId)
{
    public const int MaxMonths = 60;
}

/// <summary>
/// GET /reports/expenses/comparison: o período (<c>from</c> a <c>to</c>) contra a base (<c>baseFrom</c> a <c>baseTo</c>).
/// Sem período, o mês atual; sem base, o período imediatamente anterior, com a mesma quantidade de meses.
/// </summary>
public sealed record ExpenseComparisonQuery(string? From, string? To, string? BaseFrom, string? BaseTo);

/// <summary>
/// Variação de um valor para outro. <see cref="Percent"/> é <c>null</c> quando o valor de partida é zero ou negativo:
/// não existe percentual que faça sentido.
/// </summary>
public sealed record ExpenseChange(decimal Amount, decimal? Percent);

/// <summary>Despesas realizadas mês a mês, no total e por categoria.</summary>
public sealed record ExpenseHistoryResponse(
    string From,
    string To,
    decimal Total,
    IReadOnlyList<MonthlyExpense> Months,
    ExpenseIndicators Indicators,
    IReadOnlyList<CategoryExpenseHistory> Categories);

/// <summary>
/// Total de um mês. <see cref="IsPartial"/>: é o mês atual, que ainda não terminou. <see cref="ChangeFromPrevious"/> é
/// <c>null</c> no primeiro mês do período.
/// </summary>
public sealed record MonthlyExpense(string Month, bool IsPartial, decimal Amount, ExpenseChange? ChangeFromPrevious);

/// <summary>
/// Indicadores calculados só com os meses terminados (<see cref="CompletedMonths"/>), inclusive os zerados; sem nenhum,
/// tudo é <c>null</c>. Em empate, o maior e o menor são o mês mais antigo.
/// </summary>
public sealed record ExpenseIndicators(
    int CompletedMonths,
    int MonthsWithExpenses,
    decimal? MonthlyAverage,
    MonthAmount? Highest,
    MonthAmount? Lowest,
    ExpenseTrend? Trend);

public sealed record MonthAmount(string Month, decimal Amount);

/// <summary>
/// Média mensal da primeira metade dos meses terminados contra a da segunda (com quantidade ímpar, o mês do meio fica de
/// fora). Precisa de dois meses terminados.
/// </summary>
public sealed record ExpenseTrend(TrendDirection Direction, decimal FirstHalfAverage, decimal SecondHalfAverage);

public enum TrendDirection
{
    Decrease,
    Stable,
    Increase,
}

/// <summary>
/// Uma categoria no período. <see cref="Total"/> e <see cref="Months"/> somam as subcategorias; <see cref="DirectTotal"/>
/// é só o lançado nela. <see cref="Share"/> é a participação (%) na soma das categorias principais com gasto positivo;
/// <c>null</c> quando o valor não é positivo (só estornos).
/// </summary>
public sealed record CategoryExpenseHistory(
    Guid CategoryId,
    string Name,
    Guid? ParentCategoryId,
    bool IsArchived,
    decimal Total,
    decimal DirectTotal,
    decimal? Share,
    IReadOnlyList<CategoryMonthlyExpense> Months,
    IReadOnlyList<CategoryExpenseHistory> Children);

public sealed record CategoryMonthlyExpense(string Month, decimal Amount, decimal? Share);

/// <summary>
/// Comparação de dois períodos. Com <see cref="SameDuration"/> <c>false</c> (quantidade de meses diferente, ou só um deles
/// inclui o mês atual, incompleto), compare pelas médias mensais. O maior aumento e a maior redução são em reais, entre as
/// categorias principais; <c>null</c> se nenhuma aumentou ou reduziu.
/// </summary>
public sealed record ExpenseComparisonResponse(
    ComparedPeriod Period,
    ComparedPeriod Base,
    bool SameDuration,
    ExpenseChange Change,
    ExpenseChange MonthlyAverageChange,
    CategoryChange? LargestIncrease,
    CategoryChange? LargestDecrease,
    IReadOnlyList<CategoryExpenseComparison> Categories);

public sealed record ComparedPeriod(string From, string To, int Months, bool IsPartial, decimal Total, decimal MonthlyAverage);

public sealed record CategoryChange(Guid CategoryId, string Name, ExpenseChange Change);

/// <summary>Uma categoria nos dois períodos, somando as subcategorias.</summary>
public sealed record CategoryExpenseComparison(
    Guid CategoryId,
    string Name,
    Guid? ParentCategoryId,
    bool IsArchived,
    decimal BaseAmount,
    decimal Amount,
    ExpenseChange Change,
    IReadOnlyList<CategoryExpenseComparison> Children);
