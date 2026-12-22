using PFM.Domain.Categories;
using PFM.Domain.Common;
using PFM.Domain.Transactions;

namespace PFM.Domain.CreditCards;

/// <summary>
/// Compra no cartão, à vista (1 parcela) ou parcelada. É a despesa: conta inteira no mês da compra, e não mexe no
/// saldo de nenhuma fonte (quem mexe é o pagamento da fatura, um <see cref="TransactionType.CardPayment"/>).
/// Valor, data, cartão e parcelas não mudam depois de gravados: correção é por <see cref="Refund"/>.
/// </summary>
public sealed class CardPurchase : Entity, IUserOwned
{
    public const int MaxInstallments = 48;

    public Guid UserId { get; private set; }

    Guid? IUserOwned.UserId => UserId;

    public Guid CardId { get; private set; }

    public Guid CategoryId { get; private set; }

    public string Description { get; private set; } = string.Empty;

    public decimal TotalAmount { get; private set; }

    public DateOnly Date { get; private set; }

    public int InstallmentCount { get; private set; }

    /// <summary>Usado pelo EF Core.</summary>
    private CardPurchase()
    {
    }

    private CardPurchase(CreditCard card, DateTimeOffset createdAt)
        : base(createdAt)
    {
        UserId = card.UserId;
        CardId = card.Id;
    }

    /// <summary>Data mais antiga aceita em compra e estorno: 1 ano antes de hoje.</summary>
    public static DateOnly OldestDate(DateOnly today) => today.AddYears(-1);

    /// <summary>
    /// Registra a compra e distribui as parcelas: a 1ª na fatura da data da compra e as outras nas seguintes.
    /// O total ocupa o limite na hora.
    /// </summary>
    public static (CardPurchase Purchase, IReadOnlyList<CardInstallment> Installments) Register(
        CreditCard card, BillingCalendar calendar, Category category, Category? parent, string description,
        decimal total, DateOnly date, int installmentCount, decimal usedLimit, DateOnly today, DateTimeOffset now)
    {
        var purchase = new CardPurchase(card, now)
        {
            CategoryId = EntryRules.EnsureCategoryUsable(card.UserId, TransactionType.Expense, category, parent),
            Description = RequiredText(description),
            TotalAmount = EntryRules.ValidAmount(TransactionType.Expense, total),
            Date = ValidDate(date, today, "da compra"),
            InstallmentCount = installmentCount is >= 1 and <= MaxInstallments
                ? installmentCount
                : throw new DomainException($"O número de parcelas deve ser de 1 a {MaxInstallments}."),
        };
        var amounts = Split(total, installmentCount);
        card.EnsureCanPurchase(total, usedLimit);

        var firstCycle = calendar.CycleMonthOf(date);
        var installments = amounts
            .Select((amount, i) => new CardInstallment(purchase, calendar.InvoiceOf(firstCycle.AddMonths(i)), i + 1, amount, now))
            .ToList();
        card.RegisterOperation();
        return (purchase, installments);
    }

    /// <summary>
    /// Estorno total ou parcial, até o que ainda não foi estornado. É um crédito na fatura da data do estorno; as
    /// parcelas continuam como estão. Vale mesmo com o cartão ou a categoria arquivados.
    /// </summary>
    public CardRefund Refund(
        CreditCard card, BillingCalendar calendar, decimal amount, decimal alreadyRefunded, DateOnly date,
        string? description, DateOnly today, DateTimeOffset now)
    {
        if (card.Id != CardId)
        {
            throw new DomainException("A compra não é deste cartão.");
        }

        var refundable = TotalAmount - alreadyRefunded;
        if (refundable <= 0m)
        {
            throw new DomainException("A compra já foi totalmente estornada.");
        }

        if (EntryRules.ValidAmount(TransactionType.Expense, amount) > refundable)
        {
            throw new DomainException("O estorno não pode passar do valor da compra que ainda não foi estornado.");
        }

        if (ValidDate(date, today, "do estorno") < Date)
        {
            throw new DomainException("A data do estorno não pode ser anterior à da compra.");
        }

        var refund = new CardRefund(this, calendar.InvoiceFor(date), amount, date, EntryRules.Text(description), now);
        card.RegisterOperation();
        return refund;
    }

    public void Describe(string description) => Description = RequiredText(description);

    /// <summary>Corrige a classificação. Os estornos acompanham, porque usam a categoria da compra.</summary>
    public void Recategorize(Category category, Category? parent) =>
        CategoryId = EntryRules.EnsureCategoryUsable(UserId, TransactionType.Expense, category, parent);

    /// <summary>Parcelas iguais; os centavos que sobram ficam na primeira. A soma é sempre o total.</summary>
    internal static IReadOnlyList<decimal> Split(decimal total, int count)
    {
        var each = Math.Floor(total * 100m / count) / 100m;
        if (each <= 0m)
        {
            throw new DomainException("O valor é baixo demais para esse número de parcelas.");
        }

        return [total - (each * (count - 1)), .. Enumerable.Repeat(each, count - 1)];
    }

    private static DateOnly ValidDate(DateOnly date, DateOnly today, string what)
    {
        if (date > today)
        {
            throw new DomainException($"A data {what} não pode ser futura.");
        }

        return date >= OldestDate(today)
            ? date
            : throw new DomainException($"A data {what} pode ser no máximo 1 ano antes de hoje.");
    }

    private static string RequiredText(string? value) =>
        EntryRules.Text(value) ?? throw new DomainException("Descrição é obrigatória.");
}
