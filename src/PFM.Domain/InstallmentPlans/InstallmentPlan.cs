using System.Text;
using PFM.Domain.Accounts;
using PFM.Domain.Categories;
using PFM.Domain.Common;
using PFM.Domain.Recurrences;
using PFM.Domain.Transactions;

namespace PFM.Domain.InstallmentPlans;

/// <summary>
/// Compromisso parcelado fora do cartão (loja, boleto, curso, empréstimo). É uma obrigação, não uma despesa: a despesa
/// nasce quando a parcela é paga, um lançamento comum na data do pagamento.
/// <para>
/// Nada calculado é gravado: situação, total atual, pago e restante saem das parcelas e dos pagamentos
/// (<see cref="PlanStatement"/>). Toda operação nas parcelas chama <see cref="RegisterOperation"/>: com o
/// <c>rowversion</c> do banco, duas operações simultâneas no mesmo compromisso não passam as duas.
/// </para>
/// </summary>
public sealed class InstallmentPlan : Entity, IUserOwned
{
    public const int MaxInstallments = 48;

    public const int NotesMaxLength = 1000;

    /// <summary>Quantos anos no futuro um vencimento pode ficar.</summary>
    public const int MaxYearsAhead = 10;

    public Guid UserId { get; private set; }

    Guid? IUserOwned.UserId => UserId;

    public string Description { get; private set; } = string.Empty;

    public string? Notes { get; private set; }

    /// <summary>Total contratado no cadastro. Nunca muda; o total atual acompanha as parcelas (decisão 2 de 22/12).</summary>
    public decimal OriginalAmount { get; private set; }

    public int InstallmentCount { get; private set; }

    public DateOnly FirstDueDate { get; private set; }

    /// <summary>Categoria das despesas dos próximos pagamentos.</summary>
    public Guid CategoryId { get; private set; }

    /// <summary>Fonte sugerida para os pagamentos; cada pagamento pode usar outra.</summary>
    public Guid SourceId { get; private set; }

    /// <summary>Quantas operações as parcelas já tiveram (só para a concorrência, ver a classe).</summary>
    public int OperationCount { get; private set; }

    /// <summary>Usado pelo EF Core.</summary>
    private InstallmentPlan()
    {
    }

    private InstallmentPlan(Guid userId, DateTimeOffset createdAt)
        : base(createdAt) => UserId = userId;

    /// <summary>
    /// Cadastra o compromisso com todas as parcelas, uma por mês. As <paramref name="paidCount"/> primeiras já estavam
    /// pagas antes do PFM: ficam registradas assim, sem lançamento, sem despesa e sem efeito em saldo.
    /// </summary>
    public static (InstallmentPlan Plan, IReadOnlyList<PlanInstallment> Installments) Create(
        Guid userId, FinancialSource source, Category category, Category? parent, string description, string? notes,
        decimal total, int installmentCount, DateOnly firstDueDate, int paidCount, DateOnly today, DateTimeOffset now)
    {
        var plan = new InstallmentPlan(Guard.NotEmpty(userId, "Usuário"), now);
        plan.Describe(description);
        plan.Annotate(notes);
        plan.UseSource(source);
        plan.Categorize(category, parent);
        plan.OriginalAmount = EntryRules.ValidAmount(TransactionType.Expense, total);
        plan.InstallmentCount = installmentCount is >= 1 and <= MaxInstallments
            ? installmentCount
            : throw new DomainException($"O número de parcelas deve ser de 1 a {MaxInstallments}.");

        if (firstDueDate < today.AddMonths(-MaxInstallments) || firstDueDate > today.AddYears(1))
        {
            throw new DomainException($"O primeiro vencimento deve ficar entre {MaxInstallments} meses atrás e 1 ano à frente.");
        }

        if (paidCount < 0 || paidCount >= installmentCount)
        {
            throw new DomainException("As parcelas já pagas devem ser menos que o total de parcelas.");
        }

        plan.FirstDueDate = firstDueDate;
        var installments = InstallmentSplit.Of(total, installmentCount)
            .Select((amount, i) => new PlanInstallment(
                plan, i + 1, amount, RecurrenceSchedule.Nth(firstDueDate, RecurrenceFrequency.Monthly, i), i < paidCount, now))
            .ToList();
        return (plan, installments);
    }

    public void Describe(string? description) =>
        Description = EntryRules.Text(description) ?? throw new DomainException("Descrição é obrigatória.");

    public void Annotate(string? notes)
    {
        var text = notes?.Normalize(NormalizationForm.FormC).Trim();
        Notes = string.IsNullOrEmpty(text) ? null
            : text.Length <= NotesMaxLength ? text
            : throw new DomainException($"Observações devem ter no máximo {NotesMaxLength} caracteres.");
    }

    /// <summary>Vale para os próximos pagamentos; os feitos continuam na fonte em que saíram.</summary>
    public void UseSource(FinancialSource source)
    {
        EntryRules.EnsureSourceUsable(UserId, source);
        SourceId = source.Id;
    }

    /// <summary>Vale para os próximos pagamentos; os lançamentos feitos se corrigem no próprio lançamento.</summary>
    public void Categorize(Category category, Category? parent) =>
        CategoryId = EntryRules.EnsureCategoryUsable(UserId, TransactionType.Expense, category, parent);

    public void RegisterOperation() => OperationCount++;
}
