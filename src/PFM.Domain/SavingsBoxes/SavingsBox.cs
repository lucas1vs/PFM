using System.Text;
using PFM.Domain.Accounts;
using PFM.Domain.Common;
using PFM.Domain.Transactions;

namespace PFM.Domain.SavingsBoxes;

/// <summary>
/// Caixinha: dinheiro separado para uma reserva ou objetivo, com meta e prazo opcionais.
/// <list type="bullet">
/// <item>O dinheiro fica numa <see cref="FinancialSource"/> própria, do tipo <see cref="FinancialSourceType.SavingsBox"/>
/// e com o mesmo id, que guarda também o nome e o encerramento. Por isso depósito, retirada e transferência são
/// lançamentos comuns, e o saldo sai da mesma soma das outras fontes.</item>
/// <item>Integrada (<see cref="LinkedSourceId"/>): só deposita e retira da conta bancária vinculada, e o vínculo não muda.
/// Independente: a fonte é escolhida em cada movimentação.</item>
/// <item>Toda operação que muda o saldo (ou encerra e reabre) altera <see cref="OperationCount"/>, e com ele a versão da linha
/// (<c>rowversion</c>): de duas simultâneas, a segunda falha, e o saldo nunca fica negativo.</item>
/// </list>
/// </summary>
public sealed class SavingsBox : Entity, IUserOwned
{
    public const int PurposeMaxLength = 200;

    public const string LinkOnlyToBankAccountMessage = "Uma caixinha integrada só pode ser vinculada a uma conta bancária.";

    public const string DeadlineInPastMessage = "O prazo não pode ser anterior a hoje.";

    public Guid UserId { get; private set; }

    Guid? IUserOwned.UserId => UserId;

    /// <summary>Para que serve o dinheiro (texto livre, opcional).</summary>
    public string? Purpose { get; private set; }

    /// <summary>Quanto se quer juntar; <c>null</c> = sem meta.</summary>
    public decimal? TargetAmount { get; private set; }

    /// <summary>Até quando; <c>null</c> = sem prazo. Só informa: passar dele não bloqueia nada.</summary>
    public DateOnly? Deadline { get; private set; }

    /// <summary>Conta bancária da caixinha integrada; <c>null</c> = independente.</summary>
    public Guid? LinkedSourceId { get; private set; }

    /// <summary>Lançamento do saldo inicial; <c>null</c> = começou zerada.</summary>
    public Guid? OpeningTransactionId { get; private set; }

    /// <summary>Quantas operações a caixinha já teve (só para a concorrência, ver a classe).</summary>
    public int OperationCount { get; private set; }

    /// <summary>Usado pelo EF Core.</summary>
    private SavingsBox()
    {
    }

    private SavingsBox(FinancialSource account, DateTimeOffset createdAt)
        : base(account.Id, createdAt) => UserId = account.UserId;

    /// <summary>Cria a caixinha e a fonte que guarda o dinheiro dela. As duas são gravadas juntas.</summary>
    public static (SavingsBox Box, FinancialSource Account) Create(
        Guid userId, string name, string? purpose, decimal? targetAmount, DateOnly? deadline, FinancialSource? linkedSource,
        DateOnly today, DateTimeOffset now)
    {
        var account = FinancialSource.CreateForSavingsBox(userId, name, now);
        var box = new SavingsBox(account, now);
        if (linkedSource is not null)
        {
            EntryRules.EnsureSourceUsable(userId, linkedSource);
            box.LinkedSourceId = linkedSource.Type == FinancialSourceType.BankAccount
                ? linkedSource.Id
                : throw new DomainException(LinkOnlyToBankAccountMessage);
        }

        box.DescribePurpose(purpose);
        box.SetTarget(targetAmount);
        box.SetDeadline(deadline, today);
        return (box, account);
    }

    public void DescribePurpose(string? purpose)
    {
        var text = purpose?.Normalize(NormalizationForm.FormC).Trim();
        Purpose = string.IsNullOrEmpty(text) ? null
            : text.Length <= PurposeMaxLength ? text
            : throw new DomainException($"Finalidade deve ter no máximo {PurposeMaxLength} caracteres.");
    }

    public void SetTarget(decimal? amount) =>
        TargetAmount = amount is decimal value ? EntryRules.ValidAmount(TransactionType.Transfer, value) : null;

    public void SetDeadline(DateOnly? deadline, DateOnly today) =>
        Deadline = deadline < today ? throw new DomainException(DeadlineInPastMessage) : deadline;

    /// <summary>Guarda qual lançamento é o saldo inicial, para o histórico não o confundir com um depósito.</summary>
    public void RegisterOpening(Transaction opening)
    {
        if (OpeningTransactionId is not null)
        {
            throw new DomainException("A caixinha já tem saldo inicial.");
        }

        OpeningTransactionId = opening.Id;
    }

    /// <summary>A integrada só movimenta com a fonte vinculada.</summary>
    public void EnsureSourceAllowed(FinancialSource source)
    {
        EntryRules.EnsureSourceUsable(UserId, source);
        if (LinkedSourceId is Guid linked && linked != source.Id)
        {
            throw new DomainException("Esta caixinha só movimenta com a fonte vinculada a ela.");
        }
    }

    public void RegisterOperation() => OperationCount++;
}
