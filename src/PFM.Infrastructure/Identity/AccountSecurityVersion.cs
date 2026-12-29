using System.Security.Cryptography;
using System.Text;

namespace PFM.Infrastructure.Identity;

/// <summary>
/// Identifica o estado de segurança de uma conta num momento, sem guardar o SecurityStamp: ele é a chave dos códigos de 6
/// dígitos do Identity, então só o SHA-256 dele sai de AspNetUsers. O stamp é aleatório (160 bits), e o hash não tem como ser
/// revertido. Muda junto com o stamp: troca ou recuperação de senha e logout.
/// </summary>
internal static class AccountSecurityVersion
{
    public const int Length = 64;

    /// <summary><c>null</c>: conta sem SecurityStamp, que não corresponde a nenhuma versão registrada.</summary>
    public static string? Of(AppUser user) => string.IsNullOrEmpty(user.SecurityStamp)
        ? null
        : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(user.SecurityStamp)));

    public static bool Matches(AppUser user, string? version) => version is not null && version == Of(user);
}
