using PFM.Domain.Common;
using PFM.Domain.Transactions;

namespace PFM.Domain.InstallmentPlans;

/// <summary>
/// Parcela de um <see cref="InstallmentPlan"/>. Guarda só o que não dá para calcular; paga e atrasada são derivadas
/// (<see cref="PlanStatement"/>).
/// </summary>
public sealed class PlanInstallment : Entity, IUserOwned
{
    public Guid UserId { get; private set; }

    Guid? IUserOwned.UserId => UserId;

    public Guid PlanId { get; private set; }

    /// <summary>1 a <see cref="InstallmentPlan.InstallmentCount"/>.</summary>
    public int Number { get; private set; }

    public decimal Amount { get; private set; }

    public DateOnly DueDate { get; private set; }

    /// <summary>Paga antes de o compromisso entrar no PFM: não tem lançamento.</summary>
    public bool PaidBeforeTracking { get; private set; }

    public DateTimeOffset? CanceledAt { get; private set; }

    public bool IsCanceled => CanceledAt is not null;

    /// <summary>Usado pelo EF Core.</summary>
    private PlanInstallment()
    {
    }

    internal PlanInstallment(InstallmentPlan plan, int number, decimal amount, DateOnly dueDate, bool paidBefore, DateTimeOffset createdAt)
        : base(createdAt)
    {
        UserId = plan.UserId;
        PlanId = plan.Id;
        Number = number;
        Amount = amount;
        DueDate = dueDate;
        PaidBeforeTracking = paidBefore;
    }

    internal InstallmentChange Change(decimal amount, DateOnly dueDate, DateOnly today, DateTimeOffset now)
    {
        EntryRules.ValidAmount(TransactionType.Expense, amount);
        if (dueDate != DueDate && (dueDate < today || dueDate > today.AddYears(InstallmentPlan.MaxYearsAhead)))
        {
            throw new DomainException($"O novo vencimento deve ficar entre hoje e {InstallmentPlan.MaxYearsAhead} anos à frente.");
        }

        if (amount == Amount && dueDate == DueDate)
        {
            throw new DomainException($"A parcela {Number} já tem esse valor e esse vencimento.");
        }

        var change = new InstallmentChange(this, amount, dueDate, now);
        Amount = amount;
        DueDate = dueDate;
        return change;
    }

    internal void Cancel(DateTimeOffset now) => CanceledAt = now.ToUniversalTime();
}
