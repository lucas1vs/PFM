namespace PFM.Domain.Common;

/// <summary>
/// Verificações de regra reutilizadas pelas entidades. Toda falha vira <see cref="DomainException"/>.
/// </summary>
internal static class Guard
{
    public static Guid NotEmpty(Guid value, string fieldName)
    {
        if (value == Guid.Empty)
        {
            throw new DomainException($"{fieldName} é obrigatório.");
        }

        return value;
    }

    /// <summary>Exige um nome não vazio, remove espaços das pontas e limita o tamanho.</summary>
    public static string Name(string? value, int maxLength, string fieldName = "Nome")
    {
        var trimmed = value?.Trim();

        if (string.IsNullOrEmpty(trimmed))
        {
            throw new DomainException($"{fieldName} é obrigatório.");
        }

        if (trimmed.Length > maxLength)
        {
            throw new DomainException($"{fieldName} deve ter no máximo {maxLength} caracteres.");
        }

        return trimmed;
    }

    public static TEnum DefinedEnum<TEnum>(TEnum value, string fieldName)
        where TEnum : struct, Enum
    {
        if (!Enum.IsDefined(value))
        {
            throw new DomainException($"{fieldName} inválido.");
        }

        return value;
    }
}
