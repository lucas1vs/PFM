using Microsoft.AspNetCore.Identity;

namespace PFM.Infrastructure.Identity;

/// <summary>
/// Usuário da aplicação (ASP.NET Core Identity) com chave Guid.
/// O login é pelo e-mail (também usado como UserName); o usuário é chamado pelo <see cref="DisplayName"/>.
/// </summary>
public sealed class AppUser : IdentityUser<Guid>
{
    /// <summary>Nome de exibição obrigatório (NFC, sem espaços nas pontas, 2 a 100 caracteres).</summary>
    public string DisplayName { get; set; } = string.Empty;
}
