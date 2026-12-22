using PFM.Domain.Categories;
using PFM.Domain.Common;

namespace PFM.Domain.Budgets;

/// <summary>Limite pedido para uma categoria: percentual da renda ou valor fixo, nunca os dois.</summary>
public sealed record BudgetLimit(Category Category, Category? Parent, decimal? Percent, decimal? FixedAmount);

/// <summary>
/// Orçamento de um mês: limites por categoria de despesa. Nada calculado é gravado enquanto está aberto; a renda e os
/// limites são calculados na consulta.
/// <list type="bullet">
/// <item><b>Renda:</b> a confirmada no mês. <see cref="FixIncome"/> preserva a do momento; sem isso, recalcula.</item>
/// <item><b>Fechamento:</b> só por ação do usuário (decisão 5 de 22/12): o fim do mês não congela nada. Fechado, a renda e
/// os limites valem como gravados no <see cref="BudgetClosure"/>. Reabrir é explícito, e o fechamento fica no histórico.</item>
/// </list>
/// </summary>
public sealed class Budget : Entity, IUserOwned
{
    public const string ClosedMessage = "O orçamento do mês está fechado. Reabra antes de alterar.";

    public Guid UserId { get; private set; }

    Guid? IUserOwned.UserId => UserId;

    /// <summary>Dia 1º do mês de referência.</summary>
    public DateOnly Month { get; private set; }

    /// <summary>Renda preservada; <c>null</c> = acompanha a renda confirmada do mês.</summary>
    public decimal? FixedIncome { get; private set; }

    public DateTimeOffset? IncomeFixedAt { get; private set; }

    public DateTimeOffset? ClosedAt { get; private set; }

    public bool IsClosed => ClosedAt is not null;

    /// <summary>Quantas alterações já houve (só para a concorrência: com o <c>rowversion</c>, duas simultâneas não passam).</summary>
    public int OperationCount { get; private set; }

    /// <summary>Usado pelo EF Core.</summary>
    private Budget()
    {
    }

    public Budget(Guid userId, DateOnly month, DateTimeOffset createdAt)
        : base(createdAt)
    {
        UserId = Guard.NotEmpty(userId, "Usuário");
        Month = new DateOnly(month.Year, month.Month, 1);
    }

    /// <summary>
    /// Troca a distribuição inteira. Devolve os itens novos (os antigos são substituídos por quem chama). A categoria
    /// arquivada só continua se já estava no orçamento (<paramref name="current"/>).
    /// </summary>
    public IReadOnlyList<BudgetItem> SetLimits(
        IReadOnlyCollection<BudgetLimit> limits, IReadOnlyCollection<BudgetItem> current, DateTimeOffset now)
    {
        EnsureOpen();
        var ids = limits.Select(l => l.Category.Id).ToHashSet();
        if (ids.Count != limits.Count)
        {
            throw new DomainException("Cada categoria só pode ter um limite no mês: percentual ou valor fixo.");
        }

        if (limits.FirstOrDefault(l => l.Category.ParentId is Guid parent && ids.Contains(parent)) is { } repeated)
        {
            throw new DomainException(
                $"\"{repeated.Category.Name}\" já está dentro do limite da categoria principal dela. Use um dos dois.");
        }

        if (limits.Sum(l => l.Percent ?? 0m) > 100m)
        {
            throw new DomainException("A soma dos percentuais não pode passar de 100%.");
        }

        var kept = current.Select(i => i.CategoryId).ToHashSet();
        var items = limits.Select(l => new BudgetItem(this, l, kept.Contains(l.Category.Id), now)).ToList();
        OperationCount++;
        return items;
    }

    /// <summary>Preserva a renda do momento: mudanças posteriores não alteram os limites deste mês.</summary>
    public void FixIncome(decimal income, DateTimeOffset now)
    {
        EnsureOpen();
        if (FixedIncome is not null)
        {
            throw new DomainException("A renda do mês já está fixada.");
        }

        FixedIncome = income > 0m ? income : throw new DomainException("Não há renda confirmada no mês para fixar.");
        IncomeFixedAt = now.ToUniversalTime();
        OperationCount++;
    }

    /// <summary>Volta a acompanhar a renda confirmada do mês.</summary>
    public void ReleaseIncome()
    {
        EnsureOpen();
        if (FixedIncome is null)
        {
            throw new DomainException("A renda do mês não está fixada.");
        }

        FixedIncome = null;
        IncomeFixedAt = null;
        OperationCount++;
    }

    /// <summary>Fecha um mês que já terminou, congelando a renda considerada e os limites.</summary>
    public (BudgetClosure Closure, IReadOnlyList<BudgetClosureItem> Items) Close(
        IEnumerable<BudgetItem> items, decimal income, DateOnly today, DateTimeOffset now)
    {
        EnsureOpen();
        if (Month.AddMonths(1) > today)
        {
            throw new DomainException("Só um mês que já terminou pode ser fechado. Para preservar a renda antes disso, fixe a renda.");
        }

        ClosedAt = now.ToUniversalTime();
        OperationCount++;
        var closure = new BudgetClosure(this, income, now);
        return (closure, items.Select(i => new BudgetClosureItem(closure, i, i.LimitFor(income), now)).ToList());
    }

    public void Reopen(BudgetClosure closure, DateTimeOffset now)
    {
        if (!IsClosed)
        {
            throw new DomainException("O orçamento do mês não está fechado.");
        }

        closure.Reopen(this, now);
        ClosedAt = null;
        OperationCount++;
    }

    private void EnsureOpen()
    {
        if (IsClosed)
        {
            throw new DomainException(ClosedMessage);
        }
    }
}
