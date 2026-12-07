using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PFM.API.Controllers;
using PFM.Application.Common.Email;
using Serilog.Core;
using Serilog.Events;

namespace PFM.Tests.Api.Auth;

/// <summary>
/// API real (Development) apontando para o SQL Server do Testcontainers, já migrado pelo fixture.
/// Os limites de requisição vêm altos por padrão, para não interferir nos testes que não tratam deles.
/// Todos os logs do Serilog ficam em <see cref="Logs"/> e todos os e-mails em <see cref="Emails"/>
/// (nenhum e-mail sai de verdade).
/// </summary>
internal sealed class AuthApiFactory(
    string connectionString,
    int loginPermitLimit = 1_000,
    int registerPermitLimit = 1_000,
    Action<IServiceCollection>? configureServices = null,
    int verifyPermitLimit = 1_000,
    int resendPermitLimit = 1_000,
    IReadOnlyDictionary<string, string?>? settings = null) : WebApplicationFactory<Program>
{
    public static readonly Uri HttpsBaseAddress = new("https://localhost");

    public CapturingSink Logs { get; } = new();

    public CapturingEmailSender Emails { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("ConnectionStrings:DefaultConnection", connectionString);
        builder.UseSetting("RateLimiting:Login:PermitLimit", loginPermitLimit.ToString());
        builder.UseSetting("RateLimiting:Login:WindowSeconds", "60");
        builder.UseSetting("RateLimiting:Register:PermitLimit", registerPermitLimit.ToString());
        builder.UseSetting("RateLimiting:Register:WindowSeconds", "600");
        builder.UseSetting("RateLimiting:Verify:PermitLimit", verifyPermitLimit.ToString());
        builder.UseSetting("RateLimiting:Verify:WindowSeconds", "60");
        builder.UseSetting("RateLimiting:Resend:PermitLimit", resendPermitLimit.ToString());
        builder.UseSetting("RateLimiting:Resend:WindowSeconds", "600");
        PfmApiFactory.ApplyRequiredTestSettings(builder);

        // Sem piso de tempo e sem limite por usuário no reenvio, a menos que o teste peça (ver settings).
        builder.UseSetting("Authentication:ResendConfirmationMinimumMilliseconds", "0");
        builder.UseSetting("Authentication:RegisterMinimumMilliseconds", "0");
        builder.UseSetting("Authentication:CodeResend:MinIntervalSeconds", "0");
        builder.UseSetting("Authentication:CodeResend:MaxPerHour", "1000");
        foreach (var (key, value) in settings ?? new Dictionary<string, string?>())
        {
            builder.UseSetting(key, value);
        }

        builder.ConfigureTestServices(services =>
        {
            // ReadFrom.Services(services) no Program inclui este sink na configuração do Serilog.
            services.AddSingleton<ILogEventSink>(Logs);
            services.RemoveAll<IEmailSender>();
            services.AddSingleton<IEmailSender>(Emails);
            configureServices?.Invoke(services);
        });
    }

    /// <summary>Cliente HTTPS (os cookies __Host- exigem Secure) que guarda os cookies entre as chamadas.</summary>
    public ApiSession CreateSession() => new(CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = HttpsBaseAddress,
        AllowAutoRedirect = false,
        HandleCookies = true,
    }), Emails);

    /// <summary>Cliente HTTPS que NÃO trata cookies: para ler os Set-Cookie crus.</summary>
    public HttpClient CreateRawClient() => CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = HttpsBaseAddress,
        AllowAutoRedirect = false,
        HandleCookies = false,
    });
}

/// <summary>Cliente com cookies e o header CSRF, imitando o front.</summary>
internal sealed class ApiSession(HttpClient client, CapturingEmailSender emails) : IDisposable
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

    public Task<HttpResponseMessage> ConfirmEmailAsync(string email, string code) =>
        client.PostAsJsonAsync("/api/v1/auth/confirm-email", new { email, code });

    public Task<HttpResponseMessage> ResendConfirmationAsync(string email) =>
        client.PostAsJsonAsync("/api/v1/auth/confirm-email/resend", new { email });

    public Task<HttpResponseMessage> LoginAsync(string email, string password) =>
        client.PostAsJsonAsync("/api/v1/auth/login", new { email, password });

    public Task<HttpResponseMessage> VerifyAsync(string code, bool rememberDevice = false) =>
        client.PostAsJsonAsync("/api/v1/auth/login/verify", new { code, rememberDevice });

    public Task<HttpResponseMessage> ResendLoginCodeAsync() => client.PostAsync("/api/v1/auth/login/resend", content: null);

    public Task<HttpResponseMessage> LogoutAsync() => client.PostAsync("/api/v1/auth/logout", content: null);

    public Task<HttpResponseMessage> MeAsync() => client.GetAsync("/api/v1/auth/me");

    /// <summary>Cadastra e confirma o e-mail com o código recebido. Não faz login.</summary>
    public async Task<string> RegisterConfirmedAsync(string name = "Usuário de Teste", string? email = null)
    {
        email ??= NewEmail();
        await RefreshCsrfAsync();
        (await RegisterAsync(name, email, StrongPassword)).EnsureSuccessStatusCode();
        var confirm = await ConfirmEmailAsync(email, emails.LastCode(email, CapturingEmailSender.ConfirmationPurpose));
        Assert.Equal(HttpStatusCode.NoContent, confirm.StatusCode);
        return email;
    }

    /// <summary>Login completo (senha + código por e-mail), deixando a sessão autenticada e com token CSRF válido.</summary>
    public async Task LoginWithCodeAsync(string email, bool rememberDevice = false)
    {
        await RefreshCsrfAsync();
        var login = await LoginAsync(email, StrongPassword);
        Assert.Equal(HttpStatusCode.Accepted, login.StatusCode);
        var verify = await VerifyAsync(emails.LastCode(email, CapturingEmailSender.LoginCodePurpose), rememberDevice);
        Assert.Equal(HttpStatusCode.NoContent, verify.StatusCode);
        await RefreshCsrfAsync();
    }

    /// <summary>Cadastra, confirma e entra.</summary>
    public async Task<string> RegisterAndLoginAsync(string name = "Usuário de Teste")
    {
        var email = await RegisterConfirmedAsync(name);
        await LoginWithCodeAsync(email);
        return email;
    }

    public void Dispose() => client.Dispose();
}

/// <summary>Guarda os e-mails "enviados" pela API, para os testes lerem os códigos.</summary>
internal sealed partial class CapturingEmailSender : IEmailSender
{
    public const string ConfirmationPurpose = "email-confirmation";
    public const string LoginCodePurpose = "login-code";
    public const string RegistrationAttemptPurpose = "registration-attempt";

    private readonly ConcurrentQueue<EmailMessage> _messages = new();

    public IReadOnlyList<EmailMessage> Messages => _messages.ToList();

    /// <summary>Atraso simulado de cada envio (como um SMTP real). Padrão: nenhum.</summary>
    public TimeSpan SendDelay { get; set; }

    public async Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
    {
        if (SendDelay > TimeSpan.Zero)
        {
            await Task.Delay(SendDelay, cancellationToken);
        }

        _messages.Enqueue(message);
    }

    public IReadOnlyList<EmailMessage> For(string email, string? purpose = null) => _messages
        .Where(m => string.Equals(m.To, email, StringComparison.OrdinalIgnoreCase) && (purpose is null || m.Purpose == purpose))
        .ToList();

    /// <summary>Código de 6 dígitos do último e-mail com esse propósito enviado para <paramref name="email"/>.</summary>
    public string LastCode(string email, string purpose)
    {
        var message = For(email, purpose).LastOrDefault()
            ?? throw new InvalidOperationException($"Nenhum e-mail '{purpose}' enviado para o endereço do teste.");
        return CodeRegex().Match(message.TextBody).Value;
    }

    /// <summary>Todos os códigos enviados (para conferir que nenhum aparece nos logs).</summary>
    public IReadOnlyList<string> AllCodes() => _messages
        .Select(m => CodeRegex().Match(m.TextBody).Value)
        .Where(c => c.Length > 0)
        .ToList();

    [GeneratedRegex(@"\b\d{6}\b")]
    private static partial Regex CodeRegex();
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
