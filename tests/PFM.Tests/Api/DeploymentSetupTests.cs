using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using PFM.API.Hosting;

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
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment(Environments.Production);
            builder.UseSetting("ConnectionStrings:DefaultConnection", PfmApiFactory.FakeConnectionString);
            builder.UseSetting("AllowedHosts", "api.pfm.test");
            PfmApiFactory.ApplyRequiredTestSettings(builder);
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
