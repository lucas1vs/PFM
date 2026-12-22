using PFM.Domain.Common;
using PFM.Domain.Transactions;

namespace PFM.Domain.InstallmentPlans;

/// <summary>
/// Liga uma parcela ao lançamento que a quitou. Na quitação antecipada, várias parcelas apontam para o mesmo
/// lançamento. Imutável: se o lançamento for estornado, o registro fica como histórico e deixa de valer, e só as parcelas
/// ligadas a ele voltam a ficar em aberto (decisão 1 de 22/12).
/// </summary>
public sealed class InstallmentPayment : Entity, IUserOwned
{
    public Guid UserId { get; private set; }

    Guid? IUserOwned.UserId => UserId;

    public Guid PlanId { get; private set; }

    public Guid InstallmentId { get; private set; }

    public Guid TransactionId { get; private set; }

    /// <summary>Valor da parcela quitado. Na quitação com desconto, a soma passa do valor do lançamento.</summary>
    public decimal SettledAmount { get; private set; }

    public bool IsPayoff { get; private set; }

    /// <summary>Usado pelo EF Core.</summary>
    private InstallmentPayment()
    {
    }

    internal InstallmentPayment(PlanInstallment installment, Transaction transaction, bool isPayoff, DateTimeOffset createdAt)
        : base(createdAt)
    {
        UserId = installment.UserId;
        PlanId = installment.PlanId;
        InstallmentId = installment.Id;
        TransactionId = transaction.Id;
        SettledAmount = installment.Amount;
        IsPayoff = isPayoff;
    }
}
