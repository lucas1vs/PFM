using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using PFM.Tests.Infrastructure;

namespace PFM.Tests.Api.Auth;

/// <summary>
/// C9: X-Forwarded-For só vale quando vem de um proxy configurado em ForwardedHeaders:KnownProxies.
/// O IP da conexão é simulado por um middleware de teste que roda antes do pipeline da API.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class ForwardedHeadersTests(SqlServerFixture database) : IDisposable
{
    private const string Proxy = "10.0.0.1";
    private const string TestRemoteIpHeader = "X-Test-Remote-Ip";

    private readonly List<IDisposable> _disposables = [];

    public void Dispose()
    {
        foreach (var disposable in _disposables)
        {
            disposable.Dispose();
        }
    }

    [Fact]
    public async Task SemProxyConfigurado_XForwardedForEhIgnorado_ClientesDoMesmoIpDividemOLimite()
    {
        var factory = CreateFactory(knownProxy: null);
        using var first = await ClientAsync(factory, remoteIp: Proxy, forwardedFor: "203.0.113.1");
        using var second = await ClientAsync(factory, remoteIp: Proxy, forwardedFor: "203.0.113.2");

        Assert.Equal(HttpStatusCode.Unauthorized, await FailedLoginAsync(first));
        Assert.Equal(HttpStatusCode.Unauthorized, await FailedLoginAsync(first));

        Assert.Equal(HttpStatusCode.TooManyRequests, await FailedLoginAsync(second));
    }

    [Fact]
    public async Task ComProxyConfigurado_RateLimitSeparaOsClientes()
    {
        var factory = CreateFactory(knownProxy: Proxy);
        using var first = await ClientAsync(factory, remoteIp: Proxy, forwardedFor: "203.0.113.1");
        using var second = await ClientAsync(factory, remoteIp: Proxy, forwardedFor: "203.0.113.2");

        Assert.Equal(HttpStatusCode.Unauthorized, await FailedLoginAsync(first));
        Assert.Equal(HttpStatusCode.Unauthorized, await FailedLoginAsync(first));
        Assert.Equal(HttpStatusCode.TooManyRequests, await FailedLoginAsync(first));

        Assert.Equal(HttpStatusCode.Unauthorized, await FailedLoginAsync(second));
    }

    [Fact]
    public async Task ComProxyConfigurado_XForwardedForDeIpNaoConfiavelEhIgnorado()
    {
        // Um cliente que fala direto com a API (sem passar pelo proxy) não consegue trocar de IP pelo header.
        var factory = CreateFactory(knownProxy: Proxy);
        using var first = await ClientAsync(factory, remoteIp: "198.51.100.7", forwardedFor: "203.0.113.1");
        using var second = await ClientAsync(factory, remoteIp: "198.51.100.7", forwardedFor: "203.0.113.2");

        Assert.Equal(HttpStatusCode.Unauthorized, await FailedLoginAsync(first));
        Assert.Equal(HttpStatusCode.Unauthorized, await FailedLoginAsync(first));

        Assert.Equal(HttpStatusCode.TooManyRequests, await FailedLoginAsync(second));
    }

    [Fact]
    public async Task ComProxyConfigurado_UsaSoOUltimoSaltoDoXForwardedFor()
    {
        // ForwardLimit = 1: o cliente não escapa do limite colocando IPs inventados no começo da lista.
        var factory = CreateFactory(knownProxy: Proxy);
        using var first = await ClientAsync(factory, remoteIp: Proxy, forwardedFor: "1.1.1.1, 203.0.113.1");
        using var second = await ClientAsync(factory, remoteIp: Proxy, forwardedFor: "2.2.2.2, 203.0.113.1");

        Assert.Equal(HttpStatusCode.Unauthorized, await FailedLoginAsync(first));
        Assert.Equal(HttpStatusCode.Unauthorized, await FailedLoginAsync(first));

        Assert.Equal(HttpStatusCode.TooManyRequests, await FailedLoginAsync(second));
    }

    private AuthApiFactory CreateFactory(string? knownProxy)
    {
        var settings = new Dictionary<string, string?>();
        if (knownProxy is not null)
        {
            settings["ForwardedHeaders:KnownProxies:0"] = knownProxy;
        }

        var factory = new AuthApiFactory(
            database.ConnectionString,
            loginPermitLimit: 2,
            configureServices: services => services.AddSingleton<IStartupFilter, FakeRemoteIpStartupFilter>(),
            settings: settings);
        _disposables.Add(factory);
        return factory;
    }

    private static async Task<ApiSession> ClientAsync(AuthApiFactory factory, string remoteIp, string forwardedFor)
    {
        var session = factory.CreateSession();
        session.Client.DefaultRequestHeaders.Add(TestRemoteIpHeader, remoteIp);
        session.Client.DefaultRequestHeaders.Add("X-Forwarded-For", forwardedFor);
        await session.RefreshCsrfAsync();
        return session;
    }

    private static async Task<HttpStatusCode> FailedLoginAsync(ApiSession session)
    {
        using var response = await session.LoginAsync(ApiSession.NewEmail(), ApiSession.StrongPassword);
        return response.StatusCode;
    }

    /// <summary>Simula o IP da conexão TCP (o TestServer não tem um).</summary>
    private sealed class FakeRemoteIpStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                if (context.Request.Headers.TryGetValue(TestRemoteIpHeader, out var ip))
                {
                    context.Connection.RemoteIpAddress = IPAddress.Parse(ip.ToString());
                }

                return nextMiddleware(context);
            });
            next(app);
        };
    }
}
