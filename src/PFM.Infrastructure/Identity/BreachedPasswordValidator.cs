using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;

namespace PFM.Infrastructure.Identity;

/// <summary>Consulta de senhas vazadas: seção "Authentication:BreachedPasswords".</summary>
public sealed class BreachedPasswordOptions
{
    public const string SectionName = "Authentication:BreachedPasswords";

    /// <summary>Tempo máximo da consulta. Depois dele, a senha é aceita (ver <see cref="BreachedPasswordValidator"/>).</summary>
    public int TimeoutSeconds { get; set; } = 3;
}

/// <summary>
/// Recusa senhas que já apareceram em vazamentos (Have I Been Pwned, Pwned Passwords). Como é um validador do Identity, vale
/// para toda senha nova: cadastro, troca e recuperação.
/// <para>
/// <b>k-anonymity:</b> o SHA-1 é calculado aqui e só os 5 primeiros caracteres saem; o serviço devolve todos os
/// finais com esse começo, e a comparação é local. O pedido usa Add-Padding, para o tamanho da resposta não dar pistas.
/// O SHA-1 é o que o protocolo exige; a senha guardada continua com o hash do Identity.
/// </para>
/// <para>
/// <b>Serviço fora do ar:</b> a senha é aceita, com um aviso no log. As outras regras continuam valendo, e um serviço
/// externo não pode impedir ninguém de se cadastrar ou de recuperar a conta.
/// </para>
/// </summary>
internal sealed class BreachedPasswordValidator(IHttpClientFactory httpClientFactory, ILogger<BreachedPasswordValidator> logger)
    : IPasswordValidator<AppUser>
{
    public const string HttpClientName = "pwned-passwords";
    public const string ErrorCode = "PasswordCompromised";
    public const string ErrorMessage = "Esta senha já apareceu em vazamentos de dados. Escolha outra.";

    private const int PrefixLength = 5;

    // O validador vive só durante a requisição. Se a gravação precisar ser repetida, a mesma senha não é consultada de novo.
    private string? _lastHash;
    private bool _lastIsBreached;

    public async Task<IdentityResult> ValidateAsync(UserManager<AppUser> manager, AppUser user, string? password)
    {
        if (string.IsNullOrEmpty(password))
        {
            return IdentityResult.Success; // o validador padrão do Identity já recusa
        }

        var hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(password)));
        if (_lastHash != hash)
        {
            _lastIsBreached = await IsBreachedAsync(hash);
            _lastHash = hash;
        }

        return _lastIsBreached
            ? IdentityResult.Failed(new IdentityError { Code = ErrorCode, Description = ErrorMessage })
            : IdentityResult.Success;
    }

    private async Task<bool> IsBreachedAsync(string hash)
    {
        try
        {
            using var client = httpClientFactory.CreateClient(HttpClientName);
            var body = await client.GetStringAsync($"range/{hash[..PrefixLength]}");
            return Contains(body, hash.AsSpan(PrefixLength));
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or FormatException)
        {
            // Só o tipo do erro: nada sobre a senha, o hash ou o prefixo.
            logger.LogWarning("Consulta de senhas vazadas indisponível ({ErrorType}); a senha foi aceita sem essa checagem.", ex.GetType().Name);
            return false;
        }
    }

    /// <summary>
    /// Cada linha é "FINAL:QUANTIDADE". Quantidade zero é preenchimento (Add-Padding), não uma senha vazada. Uma resposta em
    /// outro formato (ex.: página de um proxy) é tratada como serviço indisponível, e não como "senha segura".
    /// </summary>
    private static bool Contains(string body, ReadOnlySpan<char> suffix)
    {
        var found = false;
        foreach (var line in body.AsSpan().EnumerateLines())
        {
            if (line.IsWhiteSpace())
            {
                continue;
            }

            var separator = line.IndexOf(':');
            if (separator != suffix.Length || !long.TryParse(line[(separator + 1)..], out var count))
            {
                throw new FormatException("Resposta fora do formato esperado.");
            }

            found |= count > 0 && line[..separator].Equals(suffix, StringComparison.OrdinalIgnoreCase);
        }

        return found;
    }
}
