using System.Text;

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

    /// <summary>
    /// Exige um nome não vazio, normaliza para Unicode NFC, remove espaços das pontas e limita o tamanho.
    /// A normalização faz "ç" composto (U+00E7) e decomposto ("c" + U+0327) virarem o mesmo texto,
    /// para que a unicidade de nomes no banco não seja contornada pela forma de escrita.
    /// O limite de caracteres é verificado depois de normalizar.
    /// </summary>
    public static string Name(string? value, int maxLength, string fieldName = "Nome")
    {
        var trimmed = value?.Normalize(NormalizationForm.FormC).Trim();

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
