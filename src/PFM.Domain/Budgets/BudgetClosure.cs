using PFM.Domain.Common;

namespace PFM.Domain.Budgets;

/// <summary>
/// Um fechamento do mês, com a renda congelada (os limites ficam em <see cref="BudgetClosureItem"/>). Nunca é apagado:
/// reabrir só marca <see cref="ReopenedAt"/>, e um novo fechamento cria outro registro.
/// </summary>
public sealed class BudgetClosure : Entity, IUserOwned
{
    public Guid UserId { get; private set; }

    Guid? IUserOwned.UserId => UserId;

    public Guid BudgetId { get; private set; }

    public decimal Income { get; private set; }

    public DateTimeOffset? ReopenedAt { get; private set; }

    /// <summary>Usado pelo EF Core.</summary>
    private BudgetClosure()
    {
    }

    internal BudgetClosure(Budget budget, decimal income, DateTimeOffset closedAt)
        : base(closedAt)
    {
        UserId = budget.UserId;
        BudgetId = budget.Id;
        Income = income;
    }

    internal void Reopen(Budget budget, DateTimeOffset now)
    {
        if (budget.Id != BudgetId || ReopenedAt is not null)
        {
            throw new DomainException("Este não é o fechamento atual do orçamento.");
        }

        ReopenedAt = now.ToUniversalTime();
    }
}

/// <summary>Limite congelado de uma categoria em um fechamento. Imutável.</summary>
public sealed class BudgetClosureItem : Entity, IUserOwned
{
    public Guid UserId { get; private set; }

    Guid? IUserOwned.UserId => UserId;

    public Guid ClosureId { get; private set; }

    public Guid CategoryId { get; private set; }

    public decimal? Percent { get; private set; }

    public decimal? FixedAmount { get; private set; }

    public decimal Limit { get; private set; }

    /// <summary>Usado pelo EF Core.</summary>
    private BudgetClosureItem()
    {
    }

    internal BudgetClosureItem(BudgetClosure closure, BudgetItem item, decimal limit, DateTimeOffset createdAt)
        : base(createdAt)
    {
        UserId = closure.UserId;
        ClosureId = closure.Id;
        CategoryId = item.CategoryId;
        Percent = item.Percent;
        FixedAmount = item.FixedAmount;
        Limit = limit;
    }
}
