using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using PFM.API.Hosting;
using PFM.Tests.Infrastructure;

namespace PFM.Tests.Api;

/// <summary>Chaves do Data Protection: persistência, proteção por certificado, troca de certificado e configuração obrigatória.</summary>
public sealed class DataProtectionSetupTests : IDisposable
{
    private readonly DataProtectionFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    [Fact]
    public void Producao_ReinicioComAsMesmasChaves_AindaLeOQueFoiProtegido()
    {
        var settings = _folder.Settings(_folder.CreateCertificate());

        var cookie = Protect(settings);

        Assert.Equal("sessão", Unprotect(settings, cookie)); // outro processo: container de serviços novo
        Assert.Single(Directory.GetFiles(_folder.KeysPath)); // nenhuma chave nova, e o teste de gravação não deixou arquivo
    }

    [Fact]
    public void Producao_ChaveEmRepouso_FicaCifradaPeloCertificado()
    {
        Protect(_folder.Settings(_folder.CreateCertificate()));

        var xml = File.ReadAllText(Assert.Single(Directory.GetFiles(_folder.KeysPath)));

        Assert.Contains("EncryptedData", xml, StringComparison.Ordinal);
        Assert.DoesNotContain("<masterKey", xml, StringComparison.Ordinal);
    }

    [Fact]
    public void TrocaDeCertificado_ComOAnteriorConfigurado_MantemOsCookies()
    {
        var old = _folder.CreateCertificate();
        var cookie = Protect(_folder.Settings(old));
        var settings = _folder.Settings(_folder.CreateCertificate());

        Assert.ThrowsAny<Exception>(() => Unprotect(settings, cookie)); // sem o anterior, a chave antiga não abre

        settings["DataProtection:PreviousCertificates:0:Path"] = old;
        settings["DataProtection:PreviousCertificates:0:Password"] = DataProtectionFolder.Password;
        Assert.Equal("sessão", Unprotect(settings, cookie));
    }

    [Fact]
    public void CertificadoAnteriorVencido_AindaServeParaLerAsChavesAntigas()
    {
        var expired = _folder.CreateCertificate(DateTimeOffset.UtcNow.AddDays(-30), DateTimeOffset.UtcNow.AddDays(-1));
        var settings = _folder.Settings(_folder.CreateCertificate());
        settings["DataProtection:PreviousCertificates:0:Path"] = expired;
        settings["DataProtection:PreviousCertificates:0:Password"] = DataProtectionFolder.Password;

        Assert.Equal("sessão", Unprotect(settings, Protect(settings)));
    }

    [Fact]
    public void Development_SemConfiguracao_NaoExigeCertificado()
    {
        using var provider = Build([], Environments.Development);

        Assert.NotNull(provider.GetRequiredService<IDataProtectionProvider>());
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public void ForaDeDevelopment_SemConfiguracao_NaoSobe(string environment)
    {
        AssertInvalid([], "DataProtection:KeysPath", environment);
    }

    [Theory]
    [InlineData("DataProtection:KeysPath", "", "KeysPath")]
    [InlineData("DataProtection:KeysPath", "pasta/relativa", "absoluto")]
    [InlineData("DataProtection:KeysPath", "/pfm-pasta-que-nao-existe", "não existe")]
    [InlineData("DataProtection:CertificatePath", "", "CertificatePath")]
    [InlineData("DataProtection:CertificatePath", "/pfm-nao-existe.pfx", "Não foi possível abrir")]
    [InlineData("DataProtection:CertificatePassword", "senha-errada", "Não foi possível abrir")]
    public void ConfiguracaoIncompletaOuInvalida_NaoSobe(string key, string value, string expected)
    {
        var settings = _folder.Settings(_folder.CreateCertificate());
        settings[key] = value;

        var ex = AssertInvalid(settings, expected);

        Assert.DoesNotContain("senha-errada", ex.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(DataProtectionFolder.Password, ex.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void ConfiguracaoPelaMetade_TambemFalhaEmDevelopment()
    {
        AssertInvalid(new() { ["DataProtection:KeysPath"] = _folder.KeysPath }, "CertificatePath", Environments.Development);
    }

    [Fact]
    public void CertificadoVencidoOuAindaNaoValido_NaoSobe()
    {
        var now = DateTimeOffset.UtcNow;

        AssertInvalid(_folder.Settings(_folder.CreateCertificate(now.AddDays(-30), now.AddDays(-1))), "fora da validade");
        AssertInvalid(_folder.Settings(_folder.CreateCertificate(now.AddDays(1), now.AddDays(30))), "fora da validade");
    }

    [Fact]
    public void CertificadoSemChaveRsa_NaoSobe()
    {
        AssertInvalid(_folder.Settings(_folder.CreateEcdsaCertificate()), "RSA");
    }

    [Fact]
    public void CertificadoNaPastaDasChaves_NaoSobe()
    {
        AssertInvalid(_folder.Settings(_folder.CreateCertificate(folder: _folder.KeysPath)), "não pode ficar na pasta das chaves");
    }

    private static InvalidOperationException AssertInvalid(Dictionary<string, string?> settings, string expected, string environment = "Production")
    {
        var ex = Assert.Throws<InvalidOperationException>(() => Build(settings, environment).Dispose());
        Assert.Contains(expected, ex.Message);
        return ex;
    }

    private static string Protect(Dictionary<string, string?> settings)
    {
        using var provider = Build(settings, Environments.Production);
        return provider.GetRequiredService<IDataProtectionProvider>().CreateProtector("teste").Protect("sessão");
    }

    private static string Unprotect(Dictionary<string, string?> settings, string value)
    {
        using var provider = Build(settings, Environments.Production);
        return provider.GetRequiredService<IDataProtectionProvider>().CreateProtector("teste").Unprotect(value);
    }

    private static ServiceProvider Build(Dictionary<string, string?> settings, string environment)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddPersistentDataProtection(
            new ConfigurationBuilder().AddInMemoryCollection(settings).Build(), new FakeEnvironment(environment), TimeProvider.System);
        return services.BuildServiceProvider();
    }

    private sealed class FakeEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "PFM";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
