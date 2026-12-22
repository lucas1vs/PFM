namespace PFM.Domain.Budgets;

public enum BudgetStatus
{
    /// <summary>Abaixo de 80% do limite.</summary>
    WithinLimit,

    /// <summary>De 80% até antes de 100%.</summary>
    Warning,

    /// <summary>Exatamente 100%.</summary>
    Reached,

    /// <summary>Acima de 100%.</summary>
    Exceeded,

    /// <summary>Limite percentual num mês ainda sem renda: não há limite para comparar.</summary>
    NoIncome,
}

/// <summary>Realizado contra o limite. Só informa: nenhuma despesa é bloqueada.</summary>
public sealed record BudgetUsage(decimal Limit, decimal Realized, BudgetStatus Status)
{
    public const decimal WarningPercent = 80m;

    public decimal Remaining => Limit - Realized;

    /// <summary>Quanto do limite foi consumido, com 2 casas; <c>null</c> se o limite é zero.</summary>
    public decimal? ConsumedPercent => Limit > 0m ? Math.Round(Realized / Limit * 100m, 2, MidpointRounding.AwayFromZero) : null;

    /// <summary>A situação usa os valores exatos, não o percentual arredondado.</summary>
    public static BudgetUsage Of(decimal limit, decimal realized, bool withoutIncome) => new(limit, realized,
        withoutIncome ? BudgetStatus.NoIncome
        : realized > limit ? BudgetStatus.Exceeded
        : realized == limit && limit > 0m ? BudgetStatus.Reached
        : limit > 0m && realized * 100m >= limit * WarningPercent ? BudgetStatus.Warning
        : BudgetStatus.WithinLimit);
}
