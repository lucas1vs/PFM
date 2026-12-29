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

    /// <summary>Folga sobre o tamanho real do token de recuperação (cerca de 250 caracteres).</summary>
    public const int ResetTokenMaxLength = 1000;

    /// <summary>Nome de exibição: Unicode NFC e sem espaços nas pontas.</summary>
    public static string NormalizeName(string? name) =>
        (name ?? string.Empty).Normalize(NormalizationForm.FormC).Trim();

    public static string NormalizeEmail(string? email) => (email ?? string.Empty).Trim();

    /// <summary>Códigos enviados por e-mail (confirmação e login): 6 dígitos.</summary>
    public const int CodeLength = 6;

    /// <summary>Código sem espaços (o usuário pode colar " 123 456 ").</summary>
    public static string NormalizeCode(string? code) => string.Concat((code ?? string.Empty).Where(c => !char.IsWhiteSpace(c)));

    public static bool IsValidCode(string? code)
    {
        var normalized = NormalizeCode(code);
        return normalized.Length == CodeLength && normalized.All(char.IsAsciiDigit);
    }
}
