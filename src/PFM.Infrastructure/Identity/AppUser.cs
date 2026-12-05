using Microsoft.AspNetCore.Identity;

namespace PFM.Infrastructure.Identity;

/// <summary>
/// Usuário da aplicação (ASP.NET Core Identity) com chave Guid.
/// </summary>
public sealed class AppUser : IdentityUser<Guid>
{
}
