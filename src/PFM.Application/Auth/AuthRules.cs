using System.Text;

namespace PFM.Application.Auth;

/// <summary>Regras de cadastro e login combinadas para o projeto.</summary>
public static class AuthRules
{
    public const int NameMinLength = 2;
    public const int NameMaxLength = 100;

    public const int EmailMaxLength = 256;

    // Padrão "estilo Google": mínimo 8, com maiúscula, minúscula, número e caractere especial.
    public const int PasswordMinLength = 8;
    public const int PasswordMaxLength = 128;

    /// <summary>Nome de exibição: Unicode NFC e sem espaços nas pontas.</summary>
    public static string NormalizeName(string? name) =>
        (name ?? string.Empty).Normalize(NormalizationForm.FormC).Trim();

    public static string NormalizeEmail(string? email) => (email ?? string.Empty).Trim();
}
