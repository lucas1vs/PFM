using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using PFM.API.Controllers;
using PFM.API.Hosting;
using PFM.Tests.Infrastructure;

namespace PFM.Tests.Api;

/// <summary>C8, C9 e C10: Data Protection, proxies confiáveis e hosts permitidos.</summary>
[Collection(ApiHostCollection.Name)]
public sealed class DeploymentSetupTests
{
    // ---------- C10: AllowedHosts ----------

    [Theory]
    [InlineData("*")]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("api.pfm.test;*")]
    public void AllowedHostsAberto_ForaDeDevelopment_NaoSobe(string? allowedHosts)
    {
        var ex = Assert.Throws<InvalidOperationException>(() =>
            DeploymentSetup.EnsureAllowedHostsIsRestricted(allowedHosts, new FakeEnvironment(Environments.Production)));

        Assert.Contains("AllowedHosts", ex.Message);
    }

    [Fact]
    public void AllowedHostsAberto_EmDevelopment_ContinuaComoEsta()
    {
        DeploymentSetup.EnsureAllowedHostsIsRestricted("*", new FakeEnvironment(Environments.Development));
    }

    [Fact]
    public void AllowedHostsRestrito_EmProducao_EhAceito()
    {
        DeploymentSetup.EnsureAllowedHostsIsRestricted("api.pfm.test; www.pfm.test", new FakeEnvironment(Environments.Production));
    }

    [Fact]
    public async Task EmProducao_RequisicaoComHostNaoPermitido_Da400()
    {
        using var factory = ProductionFactory();
        using var allowed = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://api.pfm.test") });
        using var other = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://outro-site.test") });

        using var ok = await allowed.GetAsync("/api/v1/auth/csrf");
        using var refused = await other.GetAsync("/api/v1/auth/csrf");

        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
    }

    // ---------- C8: Data Protection ----------

    [Fact]
    public void DataProtection_UsaONomeFixoDaAplicacao()
    {
        using var factory = new PfmApiFactory();

        var options = factory.Services.GetRequiredService<IOptions<DataProtectionOptions>>().Value;

        Assert.Equal("PFM", options.ApplicationDiscriminator);
    }

    // ---------- Login do banco ----------

    [Theory]
    [InlineData("pfm_app")]
    [InlineData("PFM_APP")]
    public void LoginDaAplicacao_ForaDeDevelopment_EhAceito(string login)
    {
        foreach (var environment in new[] { Environments.Production, Environments.Staging })
        {
            DeploymentSetup.EnsureDatabaseLoginIsRestricted(
                $"Server=db;Database=PFM;User Id={login};Password=x", new FakeEnvironment(environment));
        }
    }

    [Theory]
    [InlineData("User Id=sa")]
    [InlineData("User Id=SA")]
    [InlineData("User Id=pfm_migrator")]
    [InlineData("User Id=dbo")]
    [InlineData("User Id=outro_admin")]
    [InlineData("User Id=pfm_app2")]
    [InlineData("User Id='pfm_app '")]
    [InlineData("User Id=")]
    [InlineData("Application Name=PFM")] // sem login
    [InlineData("User Id=pfm_app;Integrated Security=true")] // entraria com a conta do Windows, não com o pfm_app
    [InlineData("User Id=pfm_app;Authentication=Active Directory Password")]
    public void OutroLogin_ForaDeDevelopment_NaoSobe_ENaoRevelaAConexao(string credentials)
    {
        var connectionString = $"Server=servidor-interno;Database=PFM;{credentials};Password=segredo-do-banco";

        foreach (var environment in new[] { Environments.Production, Environments.Staging })
        {
            var ex = Assert.Throws<InvalidOperationException>(() =>
                DeploymentSetup.EnsureDatabaseLoginIsRestricted(connectionString, new FakeEnvironment(environment)));

            Assert.Contains("pfm_app", ex.Message);
            AssertRevealsNothing(ex, "segredo-do-banco", "servidor-interno", "outro_admin");
        }

        // Em Development, a configuração local continua livre.
        DeploymentSetup.EnsureDatabaseLoginIsRestricted(connectionString, new FakeEnvironment(Environments.Development));
    }

    [Fact]
    public void ConnectionStringMalFormada_NaoRevelaPedacoDaSenha()
    {
        // Sem aspas, o que vem depois do ';' é lido como o nome de uma opção, e o SqlClient o repete no erro.
        const string connectionString = "Server=servidor-interno;User Id=pfm_app;Password=abc;resto-da-senha=1";

        var ex = Assert.Throws<InvalidOperationException>(() =>
            DeploymentSetup.EnsureDatabaseLoginIsRestricted(connectionString, new FakeEnvironment(Environments.Production)));

        AssertRevealsNothing(ex, "resto-da-senha", "servidor-interno");
    }

    [Fact]
    public void ConfiguracaoDeProducao_ComOutroLogin_NaoInicia()
    {
        using var folder = new DataProtectionFolder();
        var settings = folder.Settings(folder.CreateCertificate());
        settings["AllowedHosts"] = "api.pfm.test";

        settings["ConnectionStrings:DefaultConnection"] = "Server=db;Database=PFM;User Id=outro_admin;Password=x";
        var ex = Assert.Throws<InvalidOperationException>(Configure);
        Assert.Contains("pfm_app", ex.Message);

        settings["ConnectionStrings:DefaultConnection"] = "Server=db;Database=PFM;User Id=pfm_app;Password=x";
        Configure();

        void Configure() => new ServiceCollection().AddDeploymentSettings(
            new ConfigurationBuilder().AddInMemoryCollection(settings).Build(), new FakeEnvironment(Environments.Production));
    }

    /// <summary>ToString inclui as exceções internas, que também iriam para o log.</summary>
    private static void AssertRevealsNothing(Exception exception, params string[] secrets) =>
        Assert.All(secrets, secret => Assert.DoesNotContain(secret, exception.ToString(), StringComparison.OrdinalIgnoreCase));

    // ---------- Headers e rotas anônimas ----------

    [Fact]
    public async Task EmProducao_RespostasDaApi_TemHeadersDeSeguranca()
    {
        using var factory = ProductionFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://api.pfm.test") });

        foreach (var path in new[] { "/api/v1/auth/csrf", "/api/v1/auth/me", "/api/v1/nao-existe" })
        {
            using var response = await client.GetAsync(path);

            Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
            Assert.Equal("no-referrer", response.Headers.GetValues("Referrer-Policy").Single());
            Assert.Contains("frame-ancestors 'none'", response.Headers.GetValues("Content-Security-Policy").Single());
            Assert.True(response.Headers.CacheControl!.NoStore);
            Assert.True(response.Headers.Contains("Strict-Transport-Security"));
        }
    }

    [Fact]
    public async Task EmProducao_ErroInesperado_NaoMostraDetalhesInternos()
    {
        // O banco fictício não existe: o cadastro falha com SqlException.
        using var factory = ProductionFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://api.pfm.test") });
        var csrf = await client.GetFromJsonAsync<CsrfTokenResponse>("/api/v1/auth/csrf");
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", csrf!.Token);

        using var response = await client.PostAsJsonAsync("/api/v1/auth/confirm-email", new { email = "maria@example.com", code = "123456" });

        var body = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.DoesNotContain("Sql", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Exception", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("   at ", body, StringComparison.Ordinal);
    }

    [Fact]
    public void RotasAnonimas_SaoSoAsDocumentadas()
    {
        // Uma rota nova só fica anônima se entrar aqui e no README. Todas as outras exigem login (FallbackPolicy).
        using var factory = ProductionFactory();
        var anonymous = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null)
            .Select(endpoint => endpoint.RoutePattern.RawText)
            .Order(StringComparer.Ordinal);

        Assert.Equal(
        [
            "api/v1/auth/confirm-email",
            "api/v1/auth/confirm-email/resend",
            "api/v1/auth/csrf",
            "api/v1/auth/login",
            "api/v1/auth/login/resend",
            "api/v1/auth/login/verify",
            "api/v1/auth/password/forgot",
            "api/v1/auth/password/reset",
            "api/v1/auth/register",
        ], anonymous);
        Assert.NotNull(factory.Services.GetRequiredService<IOptions<AuthorizationOptions>>().Value.FallbackPolicy);
    }

    // ---------- C9: configuração dos proxies ----------

    [Fact]
    public void ForwardedHeaders_SemConfiguracao_NaoConfiaEmNinguem()
    {
        using var factory = new PfmApiFactory();

        var options = factory.Services.GetRequiredService<IOptions<ForwardedHeadersOptions>>().Value;

        Assert.Equal(ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto, options.ForwardedHeaders);
        Assert.Equal(1, options.ForwardLimit);
        Assert.Empty(options.KnownProxies);
        Assert.Empty(options.KnownIPNetworks);
    }

    [Fact]
    public void ForwardedHeaders_ComProxyConfigurado_ConfiaSoNele()
    {
        using var factory = new PfmApiFactory().WithWebHostBuilder(builder =>
            builder.UseSetting("ForwardedHeaders:KnownProxies:0", "10.0.0.1"));

        var options = factory.Services.GetRequiredService<IOptions<ForwardedHeadersOptions>>().Value;

        Assert.Equal([IPAddress.Parse("10.0.0.1")], options.KnownProxies);
        Assert.Empty(options.KnownIPNetworks);
    }

    [Fact]
    public void ProxyComIpInvalido_FalhaComMensagemClara()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => DeploymentSetup.ParseKnownProxies(["10.0.0.1", "proxy.local"]));

        Assert.Contains("ForwardedHeaders:KnownProxies", ex.Message);
    }

    [Fact]
    public async Task MiddlewareDoAspNet_ComListasVazias_ConfiariaEmQualquerUm()
    {
        // Documenta por que o UseForwardedHeaders só entra com proxy configurado.
        var options = new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedFor, ForwardLimit = 1 };
        options.KnownIPNetworks.Clear();
        options.KnownProxies.Clear();
        var middleware = new ForwardedHeadersMiddleware(_ => Task.CompletedTask, NullLoggerFactory.Instance, Options.Create(options));
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse("198.51.100.7");
        context.Request.Headers["X-Forwarded-For"] = "203.0.113.9";

        await middleware.Invoke(context);

        Assert.Equal(IPAddress.Parse("203.0.113.9"), context.Connection.RemoteIpAddress);
    }

    private static WebApplicationFactory<Program> ProductionFactory() => new ProductionApiFactory();

    private sealed class ProductionApiFactory : WebApplicationFactory<Program>
    {
        private readonly DataProtectionFolder _dataProtection = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment(Environments.Production);
            builder.UseSetting("ConnectionStrings:DefaultConnection", PfmApiFactory.FakeConnectionString);
            builder.UseSetting("AllowedHosts", "api.pfm.test");
            PfmApiFactory.ApplyRequiredTestSettings(builder);
            foreach (var (key, value) in _dataProtection.Settings(_dataProtection.CreateCertificate()))
            {
                builder.UseSetting(key, value);
            }

            builder.ConfigureTestServices(PfmApiFactory.RemoveEmailWorker);
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing)
            {
                _dataProtection.Dispose();
            }
        }
    }

    private sealed class FakeEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "PFM";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
