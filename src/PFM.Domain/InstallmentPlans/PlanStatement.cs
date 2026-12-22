using PFM.Domain.Common;
using PFM.Domain.Transactions;

namespace PFM.Domain.InstallmentPlans;

/// <summary>Um pagamento que ainda vale (não estornado): o lançamento e as parcelas que ele quitou.</summary>
public sealed record ActivePayment(Guid TransactionId, decimal PaidAmount, DateOnly Date, IReadOnlyList<InstallmentPayment> Items)
{
    /// <summary>Quanto a quitação abateu do valor das parcelas.</summary>
    public decimal Discount => Items.Sum(i => i.SettledAmount) - PaidAmount;
}

/// <summary>
/// O compromisso com as parcelas e os pagamentos válidos: calcula situação e valores, e faz as operações nas parcelas.
/// Total atual = pago pelo PFM + pago antes do PFM + restante. Paga e cancelada nunca mudam.
/// </summary>
public sealed class PlanStatement
{
    public const string MissingInstallmentMessage = "O compromisso não tem essa parcela.";

    private readonly Dictionary<Guid, ActivePayment> _paymentOf;

    /// <param name="plan">Compromisso.</param>
    /// <param name="installments">Todas as parcelas dele.</param>
    /// <param name="payments">Os pagamentos dele que não foram estornados.</param>
    public PlanStatement(InstallmentPlan plan, IEnumerable<PlanInstallment> installments, IEnumerable<ActivePayment> payments)
    {
        Plan = plan;
        Installments = installments.OrderBy(i => i.Number).ToList();
        Payments = payments.ToList();
        _paymentOf = Payments.SelectMany(p => p.Items.Select(i => (i.InstallmentId, Payment: p)))
            .ToDictionary(x => x.InstallmentId, x => x.Payment);
    }

    public InstallmentPlan Plan { get; }

    public IReadOnlyList<PlanInstallment> Installments { get; }

    public IReadOnlyList<ActivePayment> Payments { get; }

    public IEnumerable<PlanInstallment> Open => Installments.Where(IsOpen);

    /// <summary>Soma das parcelas não canceladas.</summary>
    public decimal Total => Installments.Where(i => !i.IsCanceled).Sum(i => i.Amount);

    /// <summary>Valor das parcelas quitadas pelo PFM, com o desconto incluído.</summary>
    public decimal Settled => Payments.Sum(p => p.Items.Sum(i => i.SettledAmount));

    public decimal Discount => Payments.Sum(p => p.Discount);

    public decimal PaidBeforeTracking => Installments.Where(i => i.PaidBeforeTracking).Sum(i => i.Amount);

    public decimal Remaining => Open.Sum(i => i.Amount);

    public InstallmentPlanStatus Status => Open.Any() ? InstallmentPlanStatus.Active
        : Installments.Any(i => i.IsCanceled) ? InstallmentPlanStatus.Ended
        : InstallmentPlanStatus.Settled;

    public ActivePayment? PaymentOf(PlanInstallment installment) => _paymentOf.GetValueOrDefault(installment.Id);

    public InstallmentStatus StatusOf(PlanInstallment installment, DateOnly today) =>
        installment.IsCanceled ? InstallmentStatus.Canceled
        : !IsOpen(installment) ? InstallmentStatus.Paid
        : installment.DueDate < today ? InstallmentStatus.Overdue
        : InstallmentStatus.Pending;

    // ---------- Operações ----------

    /// <summary>A parcela, se ainda puder ser paga, alterada ou cancelada.</summary>
    public PlanInstallment OpenInstallment(int number)
    {
        var installment = Installments.SingleOrDefault(i => i.Number == number)
            ?? throw new DomainException(MissingInstallmentMessage);
        return installment.IsCanceled ? throw new DomainException($"A parcela {number} está cancelada.")
            : IsOpen(installment) ? installment
            : throw new DomainException($"A parcela {number} já está paga.");
    }

    /// <summary>Pagamento integral de uma parcela, com a despesa já criada pelo fluxo de lançamentos.</summary>
    public InstallmentPayment Pay(PlanInstallment installment, Transaction transaction, DateTimeOffset now)
    {
        OpenInstallment(installment.Number);
        EnsureExpense(transaction);
        if (transaction.Amount != installment.Amount)
        {
            throw new DomainException("O pagamento deve ser do valor da parcela.");
        }

        Plan.RegisterOperation();
        return new InstallmentPayment(installment, transaction, isPayoff: false, now);
    }

    /// <summary>
    /// Quitação antecipada: uma despesa só, com o valor realmente pago (até o restante), quita todas as parcelas em
    /// aberto. As que já estavam pagas ficam de fora, e por isso o estorno não mexe nelas.
    /// </summary>
    public IReadOnlyList<InstallmentPayment> PayOff(Transaction transaction, DateTimeOffset now)
    {
        EnsureCanPayOff(transaction.Amount);
        EnsureExpense(transaction);
        Plan.RegisterOperation();
        return Open.Select(i => new InstallmentPayment(i, transaction, isPayoff: true, now)).ToList();
    }

    public void EnsureCanPayOff(decimal amount)
    {
        EnsureActive();
        if (amount > Remaining)
        {
            throw new DomainException("A quitação não pode passar do valor que falta pagar.");
        }
    }

    /// <summary>
    /// Muda valor e vencimento de parcelas em aberto. O total atual acompanha; o original e cada mudança ficam guardados.
    /// Antecipar é só mudar o vencimento: não cria despesa.
    /// </summary>
    public IReadOnlyList<InstallmentChange> Change(
        IEnumerable<(int Number, decimal? Amount, DateOnly? DueDate)> changes, DateOnly today, DateTimeOffset now)
    {
        var result = changes.Select(change =>
        {
            var installment = OpenInstallment(change.Number);
            return installment.Change(change.Amount ?? installment.Amount, change.DueDate ?? installment.DueDate, today, now);
        }).ToList();

        if (Total > Transaction.MaxAmount)
        {
            throw new DomainException(Transaction.AmountOutOfRangeMessage);
        }

        Plan.RegisterOperation();
        return result;
    }

    public PlanInstallment Cancel(int number, DateTimeOffset now)
    {
        var installment = OpenInstallment(number);
        installment.Cancel(now);
        Plan.RegisterOperation();
        return installment;
    }

    /// <summary>Encerra: cancela tudo o que está em aberto. O que foi pago continua como está.</summary>
    public IReadOnlyList<PlanInstallment> End(DateTimeOffset now)
    {
        EnsureActive();
        var canceled = Open.ToList();
        canceled.ForEach(i => i.Cancel(now));
        Plan.RegisterOperation();
        return canceled;
    }

    private bool IsOpen(PlanInstallment installment) =>
        !installment.IsCanceled && !installment.PaidBeforeTracking && !_paymentOf.ContainsKey(installment.Id);

    private void EnsureActive()
    {
        if (!Open.Any())
        {
            throw new DomainException("O compromisso não tem parcela em aberto.");
        }
    }

    private void EnsureExpense(Transaction transaction)
    {
        if (transaction.UserId != Plan.UserId || transaction.Type != TransactionType.Expense
            || transaction.Status != TransactionStatus.Confirmed || transaction.IsReversal)
        {
            throw new DomainException("O pagamento deve ser uma despesa confirmada do dono do compromisso.");
        }
    }
}
