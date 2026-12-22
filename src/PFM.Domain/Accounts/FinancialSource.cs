using PFM.Domain.Common;

namespace PFM.Domain.Accounts;

/// <summary>
/// Fonte financeira do usuário (conta bancária, carteira, vales...).
/// Nunca é apagada: é arquivada e pode ser reativada. O saldo não é armazenado;
/// será calculado a partir das movimentações.
/// </summary>
public sealed class FinancialSource : Entity, IUserOwned
{
    public const int NameMaxLength = 100;

    public Guid UserId { get; private set; }

    Guid? IUserOwned.UserId => UserId;

    public string Name { get; private set; } = string.Empty;

    public FinancialSourceType Type { get; private set; }

    public bool IsSavingsBox => Type == FinancialSourceType.SavingsBox;

    public bool IsArchived => ArchivedAt is not null;

    public DateTimeOffset? ArchivedAt { get; private set; }

    /// <summary>Usado pelo EF Core.</summary>
    private FinancialSource()
    {
    }

    private FinancialSource(Guid userId, string name, FinancialSourceType type, DateTimeOffset createdAt)
        : base(createdAt)
    {
        UserId = userId;
        Name = name;
        Type = type;
    }

    public static FinancialSource Create(Guid userId, string name, FinancialSourceType type, DateTimeOffset createdAt) =>
        new(
            Guard.NotEmpty(userId, "Usuário"),
            Guard.Name(name, NameMaxLength),
            Guard.DefinedEnum(type, "Tipo de fonte") != FinancialSourceType.SavingsBox
                ? type
                : throw new DomainException("Caixinha não é criada como fonte comum."),
            createdAt);

    /// <summary>Fonte que guarda o dinheiro de uma caixinha (criada só por <see cref="SavingsBoxes.SavingsBox.Create"/>).</summary>
    internal static FinancialSource CreateForSavingsBox(Guid userId, string name, DateTimeOffset createdAt) =>
        new(Guard.NotEmpty(userId, "Usuário"), Guard.Name(name, NameMaxLength), FinancialSourceType.SavingsBox, createdAt);

    /// <summary>
    /// Indica se a fonte pode receber novas movimentações comuns: só se estiver ativa. Arquivar preserva o
    /// histórico (nada é apagado); as exceções para a fonte arquivada (correções e estornos de lançamentos já
    /// existentes, decididas em 05/12) serão tratadas no módulo de movimentações.
    /// </summary>
    public bool IsUsableForNewEntries() => !IsArchived;

    public void Rename(string name) => Name = Guard.Name(name, NameMaxLength);

    public void Archive(DateTimeOffset archivedAt)
    {
        if (IsArchived)
        {
            throw new DomainException("A fonte financeira já está arquivada.");
        }

        ArchivedAt = archivedAt.ToUniversalTime();
    }

    public void Unarchive()
    {
        if (!IsArchived)
        {
            throw new DomainException("A fonte financeira não está arquivada.");
        }

        ArchivedAt = null;
    }
}
