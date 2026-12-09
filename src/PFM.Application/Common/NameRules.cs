using System.Text;

namespace PFM.Application.Common;

/// <summary>
/// A mesma normalização de nomes do domínio (NFC e sem espaços nas pontas), para a validação de entrada
/// contar o tamanho como o domínio conta.
/// </summary>
internal static class NameRules
{
    public static string Normalize(string? name) => name?.Normalize(NormalizationForm.FormC).Trim() ?? string.Empty;
}
