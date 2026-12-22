using PFM.Domain.Common;
using PFM.Domain.Transactions;

namespace PFM.Domain.CreditCards;

/// <summary>
/// Cartão de crédito do usuário, identificado só pelo nome: número, validade e código de segurança nunca são
/// guardados. Nunca é apagado: é arquivado e pode ser reativado.
/// <para>
/// O limite utilizado não é armazenado: é a soma do que ainda se deve no cartão (<see cref="CardStatement"/>).
/// Toda operação que depende dele (compra, estorno de compra, pagamento e estorno de pagamento) chama <see cref="RegisterOperation"/>, que altera o
/// cartão: com o <c>rowversion</c> do banco, duas operações simultâneas no mesmo cartão não passam as duas.
/// </para>
/// </summary>
public sealed class CreditCard : Entity, IUserOwned
{
    public const int NameMaxLength = 100;

    public const string LimitExceededMessage = "A compra passa do limite disponível do cartão.";

    public Guid UserId { get; private set; }

    Guid? IUserOwned.UserId => UserId;

    public string Name { get; private set; } = string.Empty;

    public decimal Limit { get; private set; }

    /// <summary>Dia do mês (1 a 31) em que a fatura fecha. Compra feita nesse dia já vai para a fatura seguinte.</summary>
    public int ClosingDay { get; private set; }

    public int DueDay { get; private set; }

    /// <summary>Quantas operações de compra e pagamento (e estornos delas) o cartão já teve (só para a concorrência, ver a classe).</summary>
    public int OperationCount { get; private set; }

    public DateTimeOffset? ArchivedAt { get; private set; }

    public bool IsArchived => ArchivedAt is not null;

    /// <summary>Usado pelo EF Core.</summary>
    private CreditCard()
    {
    }

    private CreditCard(Guid userId, DateTimeOffset createdAt)
        : base(createdAt) => UserId = userId;

    public static CreditCard Create(Guid userId, string name, decimal limit, int closingDay, int dueDay, DateTimeOffset createdAt) =>
        new(Guard.NotEmpty(userId, "Usuário"), createdAt)
        {
            Name = Guard.Name(name, NameMaxLength),
            Limit = ValidLimit(limit),
            ClosingDay = ValidDay(closingDay, "Dia de fechamento"),
            DueDay = ValidDay(dueDay, "Dia de vencimento"),
        };

    public void Rename(string name) => Name = Guard.Name(name, NameMaxLength);

    /// <summary>O limite novo pode ser menor que o utilizado: só bloqueia compras novas.</summary>
    public void ChangeLimit(decimal limit) => Limit = ValidLimit(limit);

    /// <summary>Só o <see cref="BillingCalendar"/> muda os dias, porque ele também ajusta as faturas.</summary>
    internal void ChangeDays(int closingDay, int dueDay)
    {
        var closing = ValidDay(closingDay, "Dia de fechamento");
        DueDay = ValidDay(dueDay, "Dia de vencimento");
        ClosingDay = closing;
    }

    /// <summary>Compra nova: cartão ativo e total dentro do disponível.</summary>
    public void EnsureCanPurchase(decimal total, decimal usedLimit)
    {
        if (IsArchived)
        {
            throw new DomainException($"O cartão \"{Name}\" está arquivado e não recebe compras novas.");
        }

        if (total > Limit - usedLimit)
        {
            throw new DomainException(LimitExceededMessage);
        }
    }

    public void RegisterOperation() => OperationCount++;

    public void Archive(DateTimeOffset archivedAt)
    {
        if (IsArchived)
        {
            throw new DomainException("O cartão já está arquivado.");
        }

        ArchivedAt = archivedAt.ToUniversalTime();
    }

    public void Unarchive()
    {
        if (!IsArchived)
        {
            throw new DomainException("O cartão não está arquivado.");
        }

        ArchivedAt = null;
    }

    private static decimal ValidLimit(decimal limit)
    {
        if (limit <= 0m)
        {
            throw new DomainException("O limite deve ser maior que zero.");
        }

        if (limit > Transaction.MaxAmount || decimal.Round(limit, 2) != limit)
        {
            throw new DomainException("Limite inválido: use até 2 casas decimais e no máximo 999.999.999.999,99.");
        }

        return limit;
    }

    private static int ValidDay(int day, string fieldName) =>
        day is >= 1 and <= 31 ? day : throw new DomainException($"{fieldName} deve ser de 1 a 31.");
}
