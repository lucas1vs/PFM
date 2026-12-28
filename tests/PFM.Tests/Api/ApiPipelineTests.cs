using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using PFM.API.Controllers;
using PFM.Application.Auth;
using PFM.Application.Common.Persistence;
using PFM.Infrastructure.Identity;
using PFM.Infrastructure.Persistence;
using PFM.Tests.Infrastructure;

namespace PFM.Tests.Api;

[Collection(ApiHostCollection.Name)]
public sealed class ApiPipelineTests(PfmApiFactory factory) : IClassFixture<PfmApiFactory>
{
    private const string SecretExceptionMessage = "detalhe-interno-que-nao-pode-vazar";

    [Fact]
    public async Task OpenApiDocument_EmDevelopment_Retorna200()
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/openapi/v1.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task OpenApiDocument_DeclaraOHeaderCsrfNasOperacoesQueAlteramEstado()
    {
        using var client = factory.CreateClient();

        using var json = JsonDocument.Parse(await client.GetStringAsync("/openapi/v1.json"));
        var root = json.RootElement;

        var scheme = root.GetProperty("components").GetProperty("securitySchemes").GetProperty("csrf");
        Assert.Equal("apiKey", scheme.GetProperty("type").GetString());
        Assert.Equal("header", scheme.GetProperty("in").GetString());
        Assert.Equal("X-CSRF-TOKEN", scheme.GetProperty("name").GetString());

        var paths = root.GetProperty("paths");
        foreach (var unsafePath in new[] { "/api/v1/auth/login", "/api/v1/auth/register", "/api/v1/auth/logout" })
        {
            var security = paths.GetProperty(unsafePath).GetProperty("post").GetProperty("security");
            Assert.Contains(security.EnumerateArray(), r => r.TryGetProperty("csrf", out _));
        }

        Assert.False(paths.GetProperty("/api/v1/auth/me").GetProperty("get").TryGetProperty("security", out _));
    }

    [Fact]
    public async Task SwaggerUi_EmDevelopment_Retorna200EApontaParaOOpenApiNativo()
    {
        using var client = factory.CreateClient();

        using var page = await client.GetAsync("/swagger/index.html");
        using var config = await client.GetAsync("/swagger/index.js");
        var script = await config.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal("text/html", page.Content.Headers.ContentType?.MediaType);
        Assert.Equal(HttpStatusCode.OK, config.StatusCode);
        Assert.Contains("/openapi/v1.json", script);
    }

    [Fact]
    public async Task ScalarEOpenApi_ForaDeDevelopment_NaoSaoExpostos()
    {
        using var dataProtection = new DataProtectionFolder();
        using var client = factory
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Production").UseSetting("AllowedHosts", "localhost");
                foreach (var (key, value) in dataProtection.Settings(dataProtection.CreateCertificate()))
                {
                    builder.UseSetting(key, value);
                }
            })
            .CreateClient();

        // Fora de Development as rotas não existem; a política padrão (exigir login) responde 401
        // antes mesmo de chegar ao 404 — nada da documentação é exposto.
        foreach (var path in new[] { "/openapi/v1.json", "/swagger/index.html", "/scalar/v1" })
        {
            using var response = await client.GetAsync(path);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.DoesNotContain("openapi", await response.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task ExcecaoNaoTratada_Retorna500ProblemDetailsSemDetalhesInternos()
    {
        // Um endpoint público real (login) cujo serviço lança: a exceção passa pelo UseExceptionHandler.
        using var client = factory
            .WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
                services.AddScoped<IAuthService, ThrowingAuthService>()))
            .CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });

        var csrf = await client.GetFromJsonAsync<CsrfTokenResponse>("/api/v1/auth/csrf");
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", csrf!.Token);

        using var response = await client.PostAsJsonAsync("/api/v1/auth/login",
            new { email = "alguem@example.com", password = "Senha@Forte1" });
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);

        using var json = JsonDocument.Parse(body);
        Assert.Equal(500, json.RootElement.GetProperty("status").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(json.RootElement.GetProperty("traceId").GetString()));
        Assert.False(json.RootElement.TryGetProperty("detail", out _));
        Assert.False(json.RootElement.TryGetProperty("exception", out _));
        Assert.DoesNotContain(SecretExceptionMessage, body);
        Assert.DoesNotContain(nameof(InvalidOperationException), body);
        Assert.DoesNotContain("   at ", body);
    }

    [Fact]
    public void ContainerDeDependencias_ResolveDbContextEServicosDoIdentity()
    {
        using var scope = factory.Services.CreateScope();
        var services = scope.ServiceProvider;

        Assert.NotNull(services.GetRequiredService<AppDbContext>());
        Assert.NotNull(services.GetRequiredService<UserManager<AppUser>>());
        Assert.NotNull(services.GetRequiredService<RoleManager<IdentityRole<Guid>>>());
        Assert.NotNull(services.GetRequiredService<SignInManager<AppUser>>());
        Assert.NotNull(services.GetRequiredService<IAuthService>());

        // A Application usa a MESMA instância do AppDbContext da requisição (filtro e proteção de dono incluídos).
        Assert.Same(services.GetRequiredService<AppDbContext>(), services.GetRequiredService<IAppDbContext>());
        Assert.Same(TimeProvider.System, services.GetRequiredService<TimeProvider>());
    }

    /// <summary>Serviço de autenticação que sempre lança, simulando uma falha inesperada.</summary>
    private sealed class ThrowingAuthService : IAuthService
    {
        public Task<RegisterResult> RegisterAsync(RegisterRequest request, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException(SecretExceptionMessage);

        public Task<LoginResult> LoginAsync(LoginRequest request, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException(SecretExceptionMessage);

        public Task<bool> ConfirmEmailAsync(ConfirmEmailRequest request, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException(SecretExceptionMessage);

        public Task ResendConfirmationAsync(ResendConfirmationRequest request, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException(SecretExceptionMessage);

        public Task<bool> VerifyLoginAsync(VerifyLoginRequest request, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException(SecretExceptionMessage);

        public Task<bool> ResendLoginCodeAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException(SecretExceptionMessage);

        public Task ForgotPasswordAsync(ForgotPasswordRequest request, CancellationToken cancellationToken = default) => throw new InvalidOperationException(SecretExceptionMessage);

        public Task<PasswordUpdateResult> ResetPasswordAsync(ResetPasswordRequest request, CancellationToken cancellationToken = default) => throw new InvalidOperationException(SecretExceptionMessage);

        public Task<PasswordUpdateResult> ChangePasswordAsync(ChangePasswordRequest request, CancellationToken cancellationToken = default) => throw new InvalidOperationException(SecretExceptionMessage);

        public Task<LogoutResult> LogoutAsync() => throw new InvalidOperationException(SecretExceptionMessage);

        public Task<UserProfile?> GetProfileAsync(Guid userId, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException(SecretExceptionMessage);
    }
}
