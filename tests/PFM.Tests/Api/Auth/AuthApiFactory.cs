using System.Collections.Concurrent;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using PFM.API.Controllers;
using Serilog.Core;
using Serilog.Events;

namespace PFM.Tests.Api.Auth;

/// <summary>
/// API real (Development) apontando para o SQL Server do Testcontainers, já migrado pelo fixture.
/// Os limites de requisição vêm altos por padrão, para não interferir nos testes que não tratam deles.
/// Todos os logs do Serilog ficam em <see cref="Logs"/>, para conferir o que nunca pode ser registrado.
/// </summary>
internal sealed class AuthApiFactory(
    string connectionString,
    int loginPermitLimit = 1_000,
    int registerPermitLimit = 1_000,
    Action<IServiceCollection>? configureServices = null) : WebApplicationFactory<Program>
{
    public static readonly Uri HttpsBaseAddress = new("https://localhost");

    public CapturingSink Logs { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("ConnectionStrings:DefaultConnection", connectionString);
        builder.UseSetting("RateLimiting:Login:PermitLimit", loginPermitLimit.ToString());
        builder.UseSetting("RateLimiting:Login:WindowSeconds", "60");
        builder.UseSetting("RateLimiting:Register:PermitLimit", registerPermitLimit.ToString());
        builder.UseSetting("RateLimiting:Register:WindowSeconds", "600");

        builder.ConfigureTestServices(services =>
        {
            // ReadFrom.Services(services) no Program inclui este sink na configuração do Serilog.
            services.AddSingleton<ILogEventSink>(Logs);
            configureServices?.Invoke(services);
        });
    }

    /// <summary>Cliente HTTPS (os cookies __Host- exigem Secure) que guarda os cookies entre as chamadas.</summary>
    public ApiSession CreateSession() => new(CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = HttpsBaseAddress,
        AllowAutoRedirect = false,
        HandleCookies = true,
    }));

    /// <summary>Cliente HTTPS que NÃO trata cookies: para ler os Set-Cookie crus.</summary>
    public HttpClient CreateRawClient() => CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = HttpsBaseAddress,
        AllowAutoRedirect = false,
        HandleCookies = false,
    });
}

/// <summary>Cliente com cookies e o header CSRF, imitando o front.</summary>
internal sealed class ApiSession(HttpClient client) : IDisposable
{
    public const string StrongPassword = "Senha@Forte1";

    public HttpClient Client => client;

    public static string NewEmail() => $"user-{Guid.NewGuid():N}@example.com";

    /// <summary>Busca um token novo. Necessário no início, depois do login e depois do logout.</summary>
    public async Task RefreshCsrfAsync()
    {
        var response = await client.GetFromJsonAsync<CsrfTokenResponse>("/api/v1/auth/csrf");
        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", response!.Token);
    }

    public Task<HttpResponseMessage> RegisterAsync(string name, string email, string password) =>
        client.PostAsJsonAsync("/api/v1/auth/register", new { name, email, password });

    public Task<HttpResponseMessage> LoginAsync(string email, string password) =>
        client.PostAsJsonAsync("/api/v1/auth/login", new { email, password });

    public Task<HttpResponseMessage> LogoutAsync() => client.PostAsync("/api/v1/auth/logout", content: null);

    public Task<HttpResponseMessage> MeAsync() => client.GetAsync("/api/v1/auth/me");

    /// <summary>Cadastra e entra, deixando a sessão autenticada e com token CSRF válido.</summary>
    public async Task<string> RegisterAndLoginAsync(string name = "Usuário de Teste")
    {
        var email = NewEmail();
        await RefreshCsrfAsync();
        (await RegisterAsync(name, email, StrongPassword)).EnsureSuccessStatusCode();
        (await LoginAsync(email, StrongPassword)).EnsureSuccessStatusCode();
        await RefreshCsrfAsync();
        return email;
    }

    public void Dispose() => client.Dispose();
}

internal sealed class CapturingSink : ILogEventSink
{
    private readonly ConcurrentQueue<LogEvent> _events = new();

    public void Emit(LogEvent logEvent) => _events.Enqueue(logEvent);

    /// <summary>Mensagens renderizadas, propriedades e exceções de todos os eventos capturados.</summary>
    public IReadOnlyList<string> RenderAll() => _events
        .Select(e => string.Join(" | ",
            e.RenderMessage(),
            string.Join(";", e.Properties.Select(p => $"{p.Key}={p.Value}")),
            e.Exception?.ToString() ?? string.Empty))
        .ToList();
}
