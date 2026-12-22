using PFM.Domain.Common;

namespace PFM.Domain.InstallmentPlans;

/// <summary>Registro de uma alteração de valor ou vencimento de uma parcela em aberto. Imutável.</summary>
public sealed class InstallmentChange : Entity, IUserOwned
{
    public Guid UserId { get; private set; }

    Guid? IUserOwned.UserId => UserId;

    public Guid PlanId { get; private set; }

    public Guid InstallmentId { get; private set; }

    public decimal PreviousAmount { get; private set; }

    public decimal NewAmount { get; private set; }

    public DateOnly PreviousDueDate { get; private set; }

    public DateOnly NewDueDate { get; private set; }

    /// <summary>Usado pelo EF Core.</summary>
    private InstallmentChange()
    {
    }

    internal InstallmentChange(PlanInstallment installment, decimal newAmount, DateOnly newDueDate, DateTimeOffset createdAt)
        : base(createdAt)
    {
        UserId = installment.UserId;
        PlanId = installment.PlanId;
        InstallmentId = installment.Id;
        PreviousAmount = installment.Amount;
        NewAmount = newAmount;
        PreviousDueDate = installment.DueDate;
        NewDueDate = newDueDate;
    }
}
