using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace PFM.Infrastructure.Identity;

/// <summary>
/// Chave do hash de e-mails nos logs: "Logging:EmailHashKey". Fica em User Secrets (desenvolvimento) ou na
/// variável de ambiente <c>Logging__EmailHashKey</c> (produção); nunca no appsettings nem no repositório.
/// </summary>
public sealed class EmailHashOptions
{
    public const string SectionName = "Logging";

    /// <summary>Tamanho mínimo da chave (caracteres). Gere com 32+ bytes aleatórios em Base64.</summary>
    public const int MinimumKeyLength = 32;

    public string EmailHashKey { get; set; } = string.Empty;
}

/// <summary>
/// Hash curto do e-mail normalizado, só para correlacionar eventos no log sem gravar o e-mail.
/// HMAC-SHA256 com chave secreta: sem a chave, ninguém com acesso aos logs consegue testar uma lista de
/// e-mails para descobrir quais têm conta (com SHA-256 puro, bastava calcular o hash de cada candidato).
/// </summary>
internal sealed class EmailHasher(IOptions<EmailHashOptions> options)
{
    private readonly byte[] _key = Encoding.UTF8.GetBytes(options.Value.EmailHashKey);

    public string Hash(string email)
    {
        var mac = HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(email.ToUpperInvariant()));
        return Convert.ToHexString(mac, 0, 8);
    }
}
