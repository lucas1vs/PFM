using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using PFM.Infrastructure.Identity;

namespace PFM.Tests.Infrastructure;

/// <summary>C3: hash dos e-mails nos logs com HMAC-SHA256 e chave secreta.</summary>
public sealed class EmailHasherTests
{
    private const string Email = "maria@example.com";
    private const string KeyA = "chave-a-com-pelo-menos-32-caracteres-aaaa";
    private const string KeyB = "chave-b-com-pelo-menos-32-caracteres-bbbb";

    [Fact]
    public void Hash_MudaComAChave()
    {
        Assert.NotEqual(Hasher(KeyA).Hash(Email), Hasher(KeyB).Hash(Email));
    }

    [Fact]
    public void Hash_EhDiferenteDoSha256Puro()
    {
        var plainSha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Email.ToUpperInvariant())), 0, 8);

        Assert.NotEqual(plainSha256, Hasher(KeyA).Hash(Email));
    }

    [Fact]
    public void Hash_EhEstavelEIgnoraMaiusculas_ParaCorrelacionarEventos()
    {
        var hasher = Hasher(KeyA);

        Assert.Equal(hasher.Hash(Email), hasher.Hash("MARIA@example.COM"));
        Assert.Equal(16, hasher.Hash(Email).Length);
        Assert.DoesNotContain("maria", hasher.Hash(Email), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("curta-demais")]
    public void SemChaveValida_AAplicacaoNaoSobe(string? key)
    {
        var ex = Assert.Throws<OptionsValidationException>(() =>
            StartupValidation.Run("Development", new Dictionary<string, string?> { ["Logging:EmailHashKey"] = key }));

        Assert.Contains("Logging:EmailHashKey", ex.Message);
    }

    [Fact]
    public void ComChaveValida_AAplicacaoSobe()
    {
        StartupValidation.Run("Production");
    }

    private static EmailHasher Hasher(string key) => new(Options.Create(new EmailHashOptions { EmailHashKey = key }));
}
