using System.Text;
using PFM.Domain.Accounts;
using PFM.Domain.Categories;
using PFM.Domain.Common;

namespace PFM.Domain.Transactions;

/// <summary>
/// Regras de uma receita ou despesa que valem tanto para o lançamento (<see cref="Transaction"/>) quanto para a
/// configuração de uma recorrência (<see cref="Recurrences.Recurrence"/>): fonte do usuário e ativa, categoria
/// visível, do tipo certo e ativa, valor e descrição. Ficam num lugar só para as duas entidades não divergirem.
/// </summary>
internal static class EntryRules
{
    /// <summary>Fonte comum do usuário (não uma caixinha) e utilizável em lançamentos novos.</summary>
    public static void EnsureSourceUsable(Guid userId, FinancialSource source)
    {
        if (source.UserId != userId)
        {
            throw new DomainException("A fonte financeira não pertence ao usuário.");
        }

        if (source.IsSavingsBox)
        {
            throw new DomainException("Caixinha só é movimentada por depósito, retirada ou transferência entre caixinhas.");
        }

        EnsureUsable(source);
    }

    public static void EnsureUsable(FinancialSource source)
    {
        if (!source.IsUsableForNewEntries())
        {
            throw new DomainException($"A fonte financeira \"{source.Name}\" está arquivada e não recebe lançamentos novos.");
        }
    }

    /// <summary>Categoria do usuário ou global, do tipo da receita/despesa e utilizável. Devolve o id.</summary>
    public static Guid EnsureCategoryUsable(Guid userId, TransactionType type, Category category, Category? parent)
    {
        if (!category.IsGlobal && category.UserId != userId)
        {
            throw new DomainException("A categoria não pertence ao usuário.");
        }

        var expected = type == TransactionType.Income ? CategoryKind.Income : CategoryKind.Expense;
        if (category.Kind != expected)
        {
            throw new DomainException(type == TransactionType.Income
                ? "Receita exige uma categoria de receita."
                : "Despesa exige uma categoria de despesa.");
        }

        if (!category.IsUsableForNewEntries(parent))
        {
            throw new DomainException("A categoria está arquivada (ou a categoria principal dela está) e não recebe lançamentos novos.");
        }

        return category.Id;
    }

    public static decimal ValidAmount(TransactionType type, decimal amount)
    {
        if (type == TransactionType.Adjustment ? amount == 0m : amount <= 0m)
        {
            throw new DomainException(type == TransactionType.Adjustment
                ? "O valor do ajuste não pode ser zero."
                : "O valor deve ser maior que zero.");
        }

        // Comparação explícita com os dois limites (sem Math.Abs): vale para qualquer decimal, inclusive decimal.MinValue.
        if (amount > Transaction.MaxAmount || amount < -Transaction.MaxAmount)
        {
            throw new DomainException(Transaction.AmountOutOfRangeMessage);
        }

        if (decimal.Round(amount, 2) != amount)
        {
            throw new DomainException("O valor deve ter no máximo 2 casas decimais.");
        }

        return amount;
    }

    /// <summary>Descrição opcional: NFC, sem espaços nas pontas, vazia vira <c>null</c>, até 200 caracteres.</summary>
    public static string? Text(string? value)
    {
        var trimmed = value?.Normalize(NormalizationForm.FormC).Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        return trimmed.Length <= Transaction.DescriptionMaxLength
            ? trimmed
            : throw new DomainException($"Descrição deve ter no máximo {Transaction.DescriptionMaxLength} caracteres.");
    }
}
