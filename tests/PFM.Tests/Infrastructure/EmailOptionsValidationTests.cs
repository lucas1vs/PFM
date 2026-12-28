using MailKit.Security;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using PFM.Infrastructure.Email;
using PFM.Tests.Api;

namespace PFM.Tests.Infrastructure;

/// <summary>C5: a seção "Email" é validada na inicialização (ValidateOnStart).</summary>
[Collection(ApiHostCollection.Name)]
public sealed class EmailOptionsValidationTests
{
    [Fact]
    public void ConfiguracaoCompleta_EhValida()
    {
        Assert.True(Validate(Valid(), Environments.Production).Succeeded);
    }

    [Fact]
    public void SemFromOuHost_EhInvalida()
    {
        var options = Valid();
        options.From = " ";
        options.Smtp.Host = "";

        var result = Validate(options, Environments.Production);

        Assert.True(result.Failed);
        Assert.Contains("Email:From", result.FailureMessage);
        Assert.Contains("Email:Smtp:Host", result.FailureMessage);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(65536)]
    public void PortaForaDe1A65535_EhInvalida(int port)
    {
        var options = Valid();
        options.Smtp.Port = port;

        Assert.Contains("Email:Smtp:Port", Validate(options, Environments.Production).FailureMessage);
    }

    [Fact]
    public void TimeoutZero_EhInvalido()
    {
        var options = Valid();
        options.Smtp.TimeoutSeconds = 0;

        Assert.Contains("Email:Smtp:TimeoutSeconds", Validate(options, Environments.Production).FailureMessage);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void UsuarioSemSenha_EhInvalido(string? password)
    {
        var options = Valid();
        options.Smtp.Username = "usuario-smtp";
        options.Smtp.Password = password;

        Assert.Contains("Email:Smtp:Password", Validate(options, Environments.Production).FailureMessage);
    }

    [Fact]
    public void UsuarioComSenha_OuSemAutenticacao_EhValido()
    {
        var withCredentials = Valid();
        withCredentials.Smtp.Username = "usuario-smtp";
        withCredentials.Smtp.Password = "senha-de-teste";

        Assert.True(Validate(withCredentials, Environments.Production).Succeeded);
        Assert.True(Validate(Valid(), Environments.Production).Succeeded); // sem Username nem Password (ex.: Mailpit)
    }

    [Fact]
    public void Inicializacao_ComUsuarioSemSenha_NaoSobe()
    {
        var ex = Assert.Throws<OptionsValidationException>(() => StartupValidation.Run("Development", new Dictionary<string, string?>
        {
            ["Email:Smtp:Username"] = "usuario-smtp",
            ["Email:Smtp:Password"] = "",
        }));

        Assert.Contains("Email:Smtp:Password", ex.Message);
    }

    [Theory]
    [InlineData("Production", false)]
    [InlineData("Staging", false)]
    [InlineData("Development", true)]
    public void SecurityNone_SoEhAceitoEmDevelopment(string environment, bool accepted)
    {
        var options = Valid();
        options.Smtp.Security = SecureSocketOptions.None;

        Assert.Equal(accepted, Validate(options, environment).Succeeded);
    }

    // Estas opções seguem em texto puro se o servidor não anunciar TLS.
    [Theory]
    [InlineData(SecureSocketOptions.Auto, false)]
    [InlineData(SecureSocketOptions.StartTlsWhenAvailable, false)]
    [InlineData(SecureSocketOptions.StartTls, true)]
    [InlineData(SecureSocketOptions.SslOnConnect, true)]
    public void ForaDeDevelopment_SoAceitaOpcoesQueExigemTls(SecureSocketOptions security, bool accepted)
    {
        var options = Valid();
        options.Smtp.Security = security;

        Assert.Equal(accepted, Validate(options, "Production").Succeeded);
    }

    [Fact]
    public void TimeoutPadrao_Eh15Segundos()
    {
        Assert.Equal(15, new EmailOptions().Smtp.TimeoutSeconds);
    }

    [Fact]
    public void Inicializacao_EmProducaoComSecurityNone_NaoSobe()
    {
        var ex = Assert.Throws<OptionsValidationException>(() =>
            StartupValidation.Run("Production", new Dictionary<string, string?> { ["Email:Smtp:Security"] = "None" }));

        Assert.Contains("Email:Smtp:Security", ex.Message);
    }

    [Theory]
    [InlineData("Email:Smtp:Host", "")]
    [InlineData("Email:From", "")]
    [InlineData("Email:Smtp:Port", "0")]
    [InlineData("Email:Smtp:TimeoutSeconds", "0")]
    public void Inicializacao_ComEmailInvalido_NaoSobe(string key, string value)
    {
        var ex = Assert.Throws<OptionsValidationException>(() =>
            StartupValidation.Run("Development", new Dictionary<string, string?> { [key] = value }));

        Assert.Contains(key, ex.Message);
    }

    [Fact]
    public void Inicializacao_EmDevelopmentComSecurityNone_Sobe()
    {
        // O Mailpit do desenvolvimento não usa TLS: em Development continua funcionando.
        using var factory = new PfmApiFactory().WithWebHostBuilder(builder => builder.UseSetting("Email:Smtp:Security", "None"));

        using var client = factory.CreateClient();
    }

    private static EmailOptions Valid() => new()
    {
        From = "PFM <no-reply@pfm.local>",
        Smtp = new EmailOptions.SmtpSettings { Host = "smtp.example.com", Port = 587, Security = SecureSocketOptions.StartTls },
    };

    private static ValidateOptionsResult Validate(EmailOptions options, string environment) =>
        new EmailOptionsValidator(new FakeEnvironment(environment)).Validate(name: null, options);

    private sealed class FakeEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "PFM";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
