using PFM.Domain.Categories;
using PFM.Domain.Common;
using PFM.Domain.Transactions;

namespace PFM.Domain.Budgets;

/// <summary>
/// Limite de uma categoria no mês. O da principal inclui as subcategorias, e por isso as duas nunca têm limite no mesmo
/// orçamento (decisão 6 de 22/12).
/// </summary>
public sealed class BudgetItem : Entity, IUserOwned
{
    public Guid UserId { get; private set; }

    Guid? IUserOwned.UserId => UserId;

    public Guid BudgetId { get; private set; }

    public Guid CategoryId { get; private set; }

    public decimal? Percent { get; private set; }

    public decimal? FixedAmount { get; private set; }

    /// <summary>Usado pelo EF Core.</summary>
    private BudgetItem()
    {
    }

    internal BudgetItem(Budget budget, BudgetLimit limit, bool alreadyBudgeted, DateTimeOffset createdAt)
        : base(createdAt)
    {
        var category = limit.Category;
        if (alreadyBudgeted)
        {
            CategoryId = category.Id;
        }
        else
        {
            CategoryId = category.Kind == CategoryKind.Expense
                ? EntryRules.EnsureCategoryUsable(budget.UserId, TransactionType.Expense, category, limit.Parent)
                : throw new DomainException("O orçamento exige uma categoria de despesa.");
        }

        if (limit.Percent is null == limit.FixedAmount is null)
        {
            throw new DomainException("Informe o percentual ou o valor fixo da categoria, um dos dois.");
        }

        if (limit.Percent is decimal percent && (percent <= 0m || percent > 100m || decimal.Round(percent, 2) != percent))
        {
            throw new DomainException("O percentual deve ser maior que 0 e até 100, com no máximo 2 casas decimais.");
        }

        UserId = budget.UserId;
        BudgetId = budget.Id;
        Percent = limit.Percent;
        FixedAmount = limit.FixedAmount is decimal amount ? EntryRules.ValidAmount(TransactionType.Expense, amount) : null;
    }

    /// <summary>
    /// Limite em reais. O percentual é arredondado para baixo, no centavo, para a soma nunca passar da renda; renda
    /// negativa (só estornos) vale zero.
    /// </summary>
    public decimal LimitFor(decimal income) =>
        FixedAmount ?? Math.Floor(Math.Max(0m, income) * Percent!.Value) / 100m;
}
