using System.Net;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PFM.Infrastructure;
using PFM.Infrastructure.Identity;
using PFM.Tests.Api;
using PFM.Tests.Api.Auth;

namespace PFM.Tests.Infrastructure;

/// <summary>Senhas vazadas (Have I Been Pwned) com HTTP simulado: k-anonymity, indisponibilidade e logs.</summary>
public sealed class BreachedPasswordValidatorTests : IDisposable
{
    private const string Password = "Senha@Forte1";

    private readonly PwnedPasswordsStub _service = new();
    private readonly RecordingLogger _logs = new();
    private readonly ServiceProvider _provider;
    private readonly IServiceScope _scope;

    public BreachedPasswordValidatorTests()
    {
        // O mesmo registro da aplicação (URL, headers, timeout e logs), só com o transporte trocado.
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = PfmApiFactory.FakeConnectionString,
            ["Authentication:BreachedPasswords:TimeoutSeconds"] = "1",
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging(logging => logging.SetMinimumLevel(LogLevel.Trace).AddProvider(_logs));
        services.AddInfrastructure(configuration);
        services.AddHttpClient(BreachedPasswordValidator.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => _service);
        _provider = services.BuildServiceProvider();
        _scope = _provider.CreateScope();
    }

    public void Dispose()
    {
        _scope.Dispose();
        _provider.Dispose();
    }

    [Fact]
    public async Task SenhaVazada_EhRecusada()
    {
        _service.Breach(Password);

        var error = Assert.Single((await ValidateAsync(Password)).Errors);

        Assert.Equal(BreachedPasswordValidator.ErrorCode, error.Code);
        Assert.Equal(BreachedPasswordValidator.ErrorMessage, error.Description);
    }

    [Fact]
    public async Task SenhaNaoVazada_OuSoPreenchimento_EhAceita()
    {
        Assert.True((await ValidateAsync(Password)).Succeeded);

        _service.Breach("Outra@Senha9", count: 0); // linha de preenchimento com o final igual não é vazamento
        Assert.True((await ValidateAsync("Outra@Senha9")).Succeeded);
    }

    [Fact]
    public async Task SoOPrefixoDoHashSaiDaAplicacao()
    {
        await ValidateAsync(Password);

        var hash = PwnedPasswordsStub.Sha1Of(Password);
        var request = Assert.Single(_service.Requests);
        Assert.Equal($"https://api.pwnedpasswords.com/range/{hash[..5]}", request.RequestUri!.AbsoluteUri);
        Assert.Null(request.Content);
        Assert.Equal("true", request.Headers.GetValues("Add-Padding").Single());
        Assert.DoesNotContain(hash[5..], request.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Password, request.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task MesmaSenhaNaMesmaRequisicao_ConsultaUmaVez()
    {
        await ValidateAsync(Password);
        await ValidateAsync(Password);
        Assert.Single(_service.Requests);

        await ValidateAsync("Outra@Senha9");
        Assert.Equal(2, _service.Requests.Count);
    }

    [Theory]
    [InlineData("erro")]
    [InlineData("limite")]
    [InlineData("formato")]
    [InlineData("timeout")]
    public async Task ServicoIndisponivel_AceitaASenhaEAvisaNoLog(string failure)
    {
        _service.StatusCode = failure switch
        {
            "erro" => HttpStatusCode.ServiceUnavailable,
            "limite" => HttpStatusCode.TooManyRequests,
            _ => HttpStatusCode.OK,
        };
        _service.Body = failure == "formato" ? "<html>página do proxy</html>" : "";
        _service.Hangs = failure == "timeout";

        var result = await ValidateAsync(Password).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(result.Succeeded);
        Assert.Contains(_logs.Lines, l => l.Contains("Consulta de senhas vazadas indisponível", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Logs_NaoTemSenhaNemHashNemPrefixo()
    {
        _service.Breach(Password);
        await ValidateAsync(Password);
        _service.StatusCode = HttpStatusCode.ServiceUnavailable;
        await ValidateAsync("Outra@Senha9");

        Assert.NotEmpty(_logs.Lines);
        foreach (var password in new[] { Password, "Outra@Senha9" })
        {
            Assert.DoesNotContain(_logs.Lines, l => l.Contains(password, StringComparison.Ordinal));
            Assert.DoesNotContain(_logs.Lines, l => l.Contains(PwnedPasswordsStub.Sha1Of(password)[..5], StringComparison.OrdinalIgnoreCase));
        }
    }

    private Task<IdentityResult> ValidateAsync(string password) =>
        _scope.ServiceProvider.GetServices<IPasswordValidator<AppUser>>().OfType<BreachedPasswordValidator>().Single()
            .ValidateAsync(null!, new AppUser(), password);

    private sealed class RecordingLogger : ILoggerProvider, ILogger
    {
        private readonly List<string> _lines = [];

        public IReadOnlyList<string> Lines => [.. _lines];

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (_lines)
            {
                _lines.Add($"{formatter(state, exception)} {exception}");
            }
        }

        public void Dispose()
        {
        }
    }
}
