using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using PFM.API.Controllers;
using PFM.Application.Auth;
using PFM.Application.Common;
using PFM.Infrastructure.Identity;
using PFM.Tests.Infrastructure;

namespace PFM.Tests.Api.Auth;

/// <summary>
/// Autenticação por cookie de ponta a ponta: API real, banco real (Testcontainers), HTTPS.
/// Cada teste sobe sua própria API (limites de requisição zerados por teste) e usa e-mails novos.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class AuthEndpointsTests(SqlServerFixture database) : IDisposable
{
    private const string CurrentUserProbePath = "/__tests/current-user";

    private readonly List<IDisposable> _disposables = [];

    public void Dispose()
    {
        foreach (var disposable in _disposables)
        {
            disposable.Dispose();
        }
    }

    // ---------- Fluxo completo ----------

    [Fact]
    public async Task Fluxo_CadastroLoginMeLogout_FuncionaDePontaAPonta()
    {
        var factory = CreateFactory();
        using var session = factory.CreateSession();
        var email = ApiSession.NewEmail();

        await session.RefreshCsrfAsync();
        using var register = await session.RegisterAsync("  Maria Souza  ", email, ApiSession.StrongPassword);
        Assert.Equal(HttpStatusCode.Accepted, register.StatusCode);

        // Cadastro não faz login automático.
        Assert.Equal(HttpStatusCode.Unauthorized, (await session.MeAsync()).StatusCode);

        using var login = await session.LoginAsync(email, ApiSession.StrongPassword);
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);

        await session.RefreshCsrfAsync();
        using var me = await session.MeAsync();
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        var profile = await me.Content.ReadFromJsonAsync<UserProfile>();
        Assert.NotNull(profile);
        Assert.NotEqual(Guid.Empty, profile.Id);
        Assert.Equal(email, profile.Email);
        Assert.Equal("Maria Souza", profile.Name);

        using var logout = await session.LogoutAsync();
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await session.MeAsync()).StatusCode);
    }

    [Fact]
    public async Task Login_ComEmailEmOutraCaixa_Entra()
    {
        var factory = CreateFactory();
        using var session = factory.CreateSession();
        var email = $"Maria.{Guid.NewGuid():N}@Example.com";

        await session.RefreshCsrfAsync();
        (await session.RegisterAsync("Maria", email, ApiSession.StrongPassword)).EnsureSuccessStatusCode();
        using var login = await session.LoginAsync("  " + email.ToUpperInvariant() + " ", ApiSession.StrongPassword);

        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
    }

    // ---------- Cookie e configuração ----------

    [Fact]
    public async Task CookieDeSessao_TemAtributosSeguros()
    {
        var factory = CreateFactory();
        using var session = factory.CreateSession();
        var email = ApiSession.NewEmail();
        await session.RefreshCsrfAsync();
        (await session.RegisterAsync("Maria", email, ApiSession.StrongPassword)).EnsureSuccessStatusCode();

        // Cliente sem tratamento de cookies, para ler o Set-Cookie cru e montar o header Cookie à mão.
        using var raw = factory.CreateRawClient();
        using var csrf = await raw.GetAsync("/api/v1/auth/csrf");
        var csrfCookie = Assert.Single(SetCookies(csrf), c => c.StartsWith("__Host-pfm-csrf=", StringComparison.Ordinal));
        var token = (await csrf.Content.ReadFromJsonAsync<CsrfTokenResponse>())!.Token;

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login")
        {
            Content = JsonContent.Create(new { email, password = ApiSession.StrongPassword }),
        };
        request.Headers.Add("X-CSRF-TOKEN", token);
        request.Headers.Add("Cookie", csrfCookie.Split(';')[0]);
        using var login = await raw.SendAsync(request);
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);

        var authCookie = Assert.Single(SetCookies(login), c => c.StartsWith("__Host-pfm=", StringComparison.Ordinal));
        AssertHostOnlySecureCookie(authCookie);
        // Sem "lembrar de mim": cookie de sessão do navegador (sem Expires/Max-Age).
        Assert.DoesNotContain("expires=", authCookie, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("max-age=", authCookie, StringComparison.OrdinalIgnoreCase);

        AssertHostOnlySecureCookie(csrfCookie);
    }

    [Fact]
    public void Configuracao_SessaoDe30MinutosDeslizanteSenhaEBloqueio()
    {
        var factory = CreateFactory();
        var cookie = factory.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(IdentityConstants.ApplicationScheme);
        var identity = factory.Services.GetRequiredService<IOptions<IdentityOptions>>().Value;

        Assert.Equal(TimeSpan.FromMinutes(30), cookie.ExpireTimeSpan);
        Assert.True(cookie.SlidingExpiration);

        Assert.Equal(8, identity.Password.RequiredLength);
        Assert.True(identity.Password.RequireUppercase);
        Assert.True(identity.Password.RequireLowercase);
        Assert.True(identity.Password.RequireDigit);
        Assert.True(identity.Password.RequireNonAlphanumeric);
        Assert.Equal(1, identity.Password.RequiredUniqueChars);
        Assert.Equal(5, identity.Lockout.MaxFailedAccessAttempts);
        Assert.Equal(TimeSpan.FromMinutes(15), identity.Lockout.DefaultLockoutTimeSpan);
        Assert.True(identity.Lockout.AllowedForNewUsers);
        Assert.True(identity.User.RequireUniqueEmail);
        Assert.False(identity.SignIn.RequireConfirmedEmail);
        Assert.Equal(TimeSpan.Zero, factory.Services.GetRequiredService<IOptions<SecurityStampValidatorOptions>>().Value.ValidationInterval);
    }

    // ---------- 401 / acesso anônimo ----------

    [Fact]
    public async Task SemLogin_Me_Retorna401ProblemDetailsSemRedirecionar()
    {
        using var session = CreateFactory().CreateSession();

        using var response = await session.MeAsync();

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Null(response.Headers.Location);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Theory]
    [InlineData("GET", "/api/v1/auth/me")]
    [InlineData("POST", "/api/v1/auth/logout")]
    [InlineData("GET", "/api/v1/rota-que-ainda-nao-existe")]
    [InlineData("GET", "/")]
    public async Task Anonimo_RotasProtegidas_SaoBloqueadas(string method, string path)
    {
        using var session = CreateFactory().CreateSession();
        await session.RefreshCsrfAsync();

        using var response = await session.Client.SendAsync(new HttpRequestMessage(new HttpMethod(method), path));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Null(response.Headers.Location);
    }

    [Fact]
    public async Task Anonimo_RotasPublicas_SaoAcessiveis()
    {
        using var session = CreateFactory().CreateSession();

        Assert.Equal(HttpStatusCode.OK, (await session.Client.GetAsync("/api/v1/auth/csrf")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await session.Client.GetAsync("/openapi/v1.json")).StatusCode);
    }

    // ---------- CSRF ----------

    [Theory]
    [InlineData("/api/v1/auth/login")]
    [InlineData("/api/v1/auth/register")]
    public async Task SemTokenCsrf_Retorna400ProblemDetails(string path)
    {
        using var session = CreateFactory().CreateSession();

        using var response = await session.Client.PostAsJsonAsync(path,
            new { name = "Maria", email = ApiSession.NewEmail(), password = ApiSession.StrongPassword });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task TokenCsrfInvalido_Retorna400()
    {
        using var session = CreateFactory().CreateSession();
        await session.RefreshCsrfAsync();
        session.Client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        session.Client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", "token-forjado");

        using var response = await session.LoginAsync(ApiSession.NewEmail(), ApiSession.StrongPassword);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task UsuarioLogado_SemTokenCsrf_NaoConsegueFazerLogout()
    {
        using var session = CreateFactory().CreateSession();
        await session.RegisterAndLoginAsync();
        session.Client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");

        using var response = await session.LogoutAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await session.MeAsync()).StatusCode);
    }

    // ---------- Senha ----------

    [Theory]
    [InlineData("Ab1!xyz", "8 e 128")] // 7 caracteres
    [InlineData("SEMMINUSCULA1!", "minúscula")]
    [InlineData("semmaiuscula1!", "maiúscula")]
    [InlineData("SemNumero!!", "número")]
    [InlineData("SemEspecial12", "caractere especial")]
    public async Task Cadastro_SenhaFraca_Retorna400ComOMotivo(string password, string expectedMessagePart)
    {
        using var session = CreateFactory().CreateSession();
        await session.RefreshCsrfAsync();

        using var response = await session.RegisterAsync("Maria", ApiSession.NewEmail(), password);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var errors = await ReadErrorsAsync(response, "Password");
        Assert.Contains(errors, e => e.Contains(expectedMessagePart, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Cadastro_SenhaAcimaDe128Caracteres_Retorna400()
    {
        using var session = CreateFactory().CreateSession();
        await session.RefreshCsrfAsync();

        using var response = await session.RegisterAsync("Maria", ApiSession.NewEmail(), "Aa1!" + new string('x', 125));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.NotEmpty(await ReadErrorsAsync(response, "Password"));
    }

    [Fact]
    public async Task Cadastro_SenhaNosLimites8E128_EAceita()
    {
        using var session = CreateFactory().CreateSession();
        await session.RefreshCsrfAsync();

        Assert.Equal(HttpStatusCode.Accepted, (await session.RegisterAsync("Maria", ApiSession.NewEmail(), "Aa1!aaaa")).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await session.RegisterAsync("Maria", ApiSession.NewEmail(), "Aa1!" + new string('x', 124))).StatusCode);
    }

    // ---------- Nome ----------

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("    ")]
    [InlineData("A")]
    [InlineData(" B ")]
    public async Task Cadastro_NomeAusenteOuCurto_Retorna400(string? name)
    {
        using var session = CreateFactory().CreateSession();
        await session.RefreshCsrfAsync();

        using var response = await session.Client.PostAsJsonAsync("/api/v1/auth/register",
            new { name, email = ApiSession.NewEmail(), password = ApiSession.StrongPassword });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.NotEmpty(await ReadErrorsAsync(response, "Name"));
    }

    [Fact]
    public async Task Cadastro_NomeLimites_2e100Aceitos_101Recusado()
    {
        using var session = CreateFactory().CreateSession();
        await session.RefreshCsrfAsync();

        Assert.Equal(HttpStatusCode.Accepted, (await session.RegisterAsync("Al", ApiSession.NewEmail(), ApiSession.StrongPassword)).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await session.RegisterAsync(new string('a', 100), ApiSession.NewEmail(), ApiSession.StrongPassword)).StatusCode);

        using var tooLong = await session.RegisterAsync(new string('a', 101), ApiSession.NewEmail(), ApiSession.StrongPassword);
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
        Assert.NotEmpty(await ReadErrorsAsync(tooLong, "Name"));
    }

    [Fact]
    public async Task Cadastro_EmailInvalido_Retorna400()
    {
        using var session = CreateFactory().CreateSession();
        await session.RefreshCsrfAsync();

        using var response = await session.RegisterAsync("Maria", "nao-e-um-email", ApiSession.StrongPassword);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.NotEmpty(await ReadErrorsAsync(response, "Email"));
    }

    // ---------- Bloqueio ----------

    [Fact]
    public async Task Login_CincoSenhasErradas_BloqueiaInclusiveASenhaCorreta()
    {
        var factory = CreateFactory();
        using var session = factory.CreateSession();
        var email = ApiSession.NewEmail();
        await session.RefreshCsrfAsync();
        (await session.RegisterAsync("Maria", email, ApiSession.StrongPassword)).EnsureSuccessStatusCode();

        for (var attempt = 1; attempt <= 5; attempt++)
        {
            using var wrong = await session.LoginAsync(email, "Errada@123");
            Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        }

        using var correct = await session.LoginAsync(email, ApiSession.StrongPassword);
        Assert.Equal(HttpStatusCode.Unauthorized, correct.StatusCode);
        Assert.Equal(AuthController.InvalidCredentialsMessage, (await ReadProblemAsync(correct)).Detail);

        using var scope = factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var user = await users.FindByEmailAsync(email);
        Assert.NotNull(user);
        Assert.True(await users.IsLockedOutAsync(user));
        var remaining = user.LockoutEnd!.Value - DateTimeOffset.UtcNow;
        Assert.InRange(remaining, TimeSpan.FromMinutes(14), TimeSpan.FromMinutes(15));
    }

    // ---------- Rate limiting ----------

    [Fact]
    public async Task Login_AcimaDoLimite_Retorna429ProblemDetails()
    {
        using var session = CreateFactory(loginPermitLimit: 2).CreateSession();
        await session.RefreshCsrfAsync();

        Assert.Equal(HttpStatusCode.Unauthorized, (await session.LoginAsync(ApiSession.NewEmail(), "Errada@123")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await session.LoginAsync(ApiSession.NewEmail(), "Errada@123")).StatusCode);
        using var limited = await session.LoginAsync(ApiSession.NewEmail(), "Errada@123");

        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Equal("application/problem+json", limited.Content.Headers.ContentType?.MediaType);
        Assert.Equal(429, (await ReadProblemAsync(limited)).Status);
    }

    [Fact]
    public async Task Cadastro_AcimaDoLimite_Retorna429()
    {
        using var session = CreateFactory(registerPermitLimit: 1).CreateSession();
        await session.RefreshCsrfAsync();

        Assert.Equal(HttpStatusCode.Accepted, (await session.RegisterAsync("Maria", ApiSession.NewEmail(), ApiSession.StrongPassword)).StatusCode);
        using var limited = await session.RegisterAsync("Maria", ApiSession.NewEmail(), ApiSession.StrongPassword);

        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Equal("application/problem+json", limited.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public void LimitesPadrao_VemDoAppsettings()
    {
        // Sem sobrescrever: os valores do appsettings.json (5/min no login, 3/10 min no cadastro).
        using var factory = new PfmApiFactory();
        var configuration = factory.Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>();

        Assert.Equal("5", configuration["RateLimiting:Login:PermitLimit"]);
        Assert.Equal("60", configuration["RateLimiting:Login:WindowSeconds"]);
        Assert.Equal("3", configuration["RateLimiting:Register:PermitLimit"]);
        Assert.Equal("600", configuration["RateLimiting:Register:WindowSeconds"]);
    }

    // ---------- Mensagens genéricas ----------

    [Fact]
    public async Task Login_EmailInexistenteESenhaErrada_TemAMesmaResposta()
    {
        using var session = CreateFactory().CreateSession();
        var email = ApiSession.NewEmail();
        await session.RefreshCsrfAsync();
        (await session.RegisterAsync("Maria", email, ApiSession.StrongPassword)).EnsureSuccessStatusCode();

        using var wrongPassword = await session.LoginAsync(email, "Errada@123");
        using var unknownEmail = await session.LoginAsync(ApiSession.NewEmail(), "Errada@123");

        Assert.Equal(HttpStatusCode.Unauthorized, wrongPassword.StatusCode);
        Assert.Equal(wrongPassword.StatusCode, unknownEmail.StatusCode);
        var a = await ReadProblemAsync(wrongPassword);
        var b = await ReadProblemAsync(unknownEmail);
        Assert.Equal("E-mail ou senha inválidos.", a.Detail);
        Assert.Equal((a.Title, a.Detail, a.Status, a.Type), (b.Title, b.Detail, b.Status, b.Type));
    }

    [Fact]
    public async Task Cadastro_EmailDuplicado_RespondeIgualAoSucessoENaoAlteraAConta()
    {
        using var session = CreateFactory().CreateSession();
        var email = ApiSession.NewEmail();
        await session.RefreshCsrfAsync();

        using var first = await session.RegisterAsync("Maria", email, ApiSession.StrongPassword);
        using var duplicate = await session.RegisterAsync("Outra Pessoa", email.ToUpperInvariant(), "Outra@Senha9");

        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        Assert.Equal(first.StatusCode, duplicate.StatusCode);
        Assert.Equal(await first.Content.ReadAsStringAsync(), await duplicate.Content.ReadAsStringAsync());

        // A conta original continua com a senha e o nome originais; o duplicado não faz login.
        Assert.Equal(HttpStatusCode.Unauthorized, (await session.MeAsync()).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await session.LoginAsync(email, "Outra@Senha9")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await session.LoginAsync(email, ApiSession.StrongPassword)).StatusCode);
        var profile = await (await session.MeAsync()).Content.ReadFromJsonAsync<UserProfile>();
        Assert.Equal("Maria", profile!.Name);
    }

    // ---------- Logs ----------

    [Fact]
    public async Task Logs_NuncaContemSenhaNemEmail()
    {
        var factory = CreateFactory();
        using var session = factory.CreateSession();
        var email = ApiSession.NewEmail();
        const string wrongPassword = "SenhaErrada@987";

        await session.RefreshCsrfAsync();
        await session.RegisterAsync("Maria", email, ApiSession.StrongPassword);
        await session.RegisterAsync("Maria", email, ApiSession.StrongPassword); // duplicado
        await session.LoginAsync(email, wrongPassword);
        await session.LoginAsync(ApiSession.NewEmail(), wrongPassword); // inexistente
        await session.LoginAsync(email, ApiSession.StrongPassword);

        var logs = factory.Logs.RenderAll();
        Assert.NotEmpty(logs);
        Assert.Contains(logs, l => l.Contains("hash", StringComparison.OrdinalIgnoreCase));
        foreach (var line in logs)
        {
            Assert.DoesNotContain(ApiSession.StrongPassword, line, StringComparison.Ordinal);
            Assert.DoesNotContain(wrongPassword, line, StringComparison.Ordinal);
            Assert.DoesNotContain(email, line, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("@example.com", line, StringComparison.OrdinalIgnoreCase);
        }
    }

    // ---------- Revogação de sessões (SecurityStamp) ----------

    [Fact]
    public async Task Logout_CookieCopiadoAntesDoLogout_PassaADar401()
    {
        var factory = CreateFactory();
        var email = await RegisterAsync(factory);
        using var raw = factory.CreateRawClient();

        var authCookie = await LoginRawAsync(raw, email);
        Assert.Equal(HttpStatusCode.OK, (await GetMeRawAsync(raw, authCookie)).StatusCode);

        // Logout com o próprio cookie; a cópia guardada antes não pode mais servir.
        var (csrfCookie, token) = await GetCsrfRawAsync(raw, authCookie);
        using var logout = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/logout");
        logout.Headers.Add("Cookie", $"{authCookie}; {csrfCookie}");
        logout.Headers.Add("X-CSRF-TOKEN", token);
        Assert.Equal(HttpStatusCode.NoContent, (await raw.SendAsync(logout)).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await GetMeRawAsync(raw, authCookie)).StatusCode);
    }

    [Fact]
    public async Task Logout_EmUmaSessao_DerrubaAsOutrasDoMesmoUsuario()
    {
        var factory = CreateFactory();
        var email = await RegisterAsync(factory);
        using var notebook = factory.CreateSession();
        using var phone = factory.CreateSession();
        await LoginSessionAsync(notebook, email);
        await LoginSessionAsync(phone, email);
        Assert.Equal(HttpStatusCode.OK, (await phone.MeAsync()).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await notebook.LogoutAsync()).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await notebook.MeAsync()).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await phone.MeAsync()).StatusCode);
    }

    [Fact]
    public async Task Logout_DepoisDele_LoginNovoFunciona()
    {
        var factory = CreateFactory();
        var email = await RegisterAsync(factory);
        using var session = factory.CreateSession();
        await LoginSessionAsync(session, email);
        Assert.Equal(HttpStatusCode.NoContent, (await session.LogoutAsync()).StatusCode);

        await LoginSessionAsync(session, email);

        Assert.Equal(HttpStatusCode.OK, (await session.MeAsync()).StatusCode);
    }

    [Fact]
    public async Task SessaoAtiva_SemLogout_ContinuaValidaEmVariasRequisicoes()
    {
        // Com validação do SecurityStamp a cada requisição, a sessão normal não pode cair sozinha.
        using var session = CreateFactory().CreateSession();
        await session.RegisterAndLoginAsync();

        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await session.MeAsync()).StatusCode);
        }
    }

    // ---------- ICurrentUser ----------

    [Fact]
    public async Task CurrentUser_TemOMesmoIdQueOMe()
    {
        var factory = CreateFactory(configureServices: services =>
            services.AddTransient<IStartupFilter, CurrentUserProbeStartupFilter>());
        using var session = factory.CreateSession();
        await session.RegisterAndLoginAsync();

        var profile = await (await session.MeAsync()).Content.ReadFromJsonAsync<UserProfile>();
        var probed = await session.Client.GetStringAsync(CurrentUserProbePath);

        Assert.Equal(profile!.Id.ToString(), probed);
    }

    // ---------- helpers ----------

    private AuthApiFactory CreateFactory(
        int loginPermitLimit = 1_000,
        int registerPermitLimit = 1_000,
        Action<IServiceCollection>? configureServices = null)
    {
        var factory = new AuthApiFactory(database.ConnectionString, loginPermitLimit, registerPermitLimit, configureServices);
        _disposables.Add(factory);
        return factory;
    }

    private static async Task<string> RegisterAsync(AuthApiFactory factory)
    {
        using var session = factory.CreateSession();
        var email = ApiSession.NewEmail();
        await session.RefreshCsrfAsync();
        (await session.RegisterAsync("Maria", email, ApiSession.StrongPassword)).EnsureSuccessStatusCode();
        return email;
    }

    private static async Task LoginSessionAsync(ApiSession session, string email)
    {
        await session.RefreshCsrfAsync();
        (await session.LoginAsync(email, ApiSession.StrongPassword)).EnsureSuccessStatusCode();
        await session.RefreshCsrfAsync();
    }

    /// <summary>Token CSRF e o par "nome=valor" do cookie, gerados para quem envia <paramref name="authCookie"/>.</summary>
    private static async Task<(string Cookie, string Token)> GetCsrfRawAsync(HttpClient raw, string? authCookie = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/csrf");
        if (authCookie is not null)
        {
            request.Headers.Add("Cookie", authCookie);
        }

        using var response = await raw.SendAsync(request);
        var cookie = SetCookies(response).Single(c => c.StartsWith("__Host-pfm-csrf=", StringComparison.Ordinal)).Split(';')[0];
        return (cookie, (await response.Content.ReadFromJsonAsync<CsrfTokenResponse>())!.Token);
    }

    /// <summary>Faz login sem cookie jar e devolve o par "nome=valor" do cookie de sessão (a "cópia").</summary>
    private static async Task<string> LoginRawAsync(HttpClient raw, string email)
    {
        var (csrfCookie, token) = await GetCsrfRawAsync(raw);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login")
        {
            Content = JsonContent.Create(new { email, password = ApiSession.StrongPassword }),
        };
        request.Headers.Add("Cookie", csrfCookie);
        request.Headers.Add("X-CSRF-TOKEN", token);
        using var response = await raw.SendAsync(request);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        return SetCookies(response).Single(c => c.StartsWith("__Host-pfm=", StringComparison.Ordinal)).Split(';')[0];
    }

    private static Task<HttpResponseMessage> GetMeRawAsync(HttpClient raw, string authCookie)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/me");
        request.Headers.Add("Cookie", authCookie);
        return raw.SendAsync(request);
    }

    private static IEnumerable<string> SetCookies(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out var values) ? values : [];

    private static void AssertHostOnlySecureCookie(string setCookie)
    {
        var attributes = setCookie.Split(';').Skip(1).Select(a => a.Trim().ToLowerInvariant()).ToList();
        Assert.Contains("path=/", attributes);
        Assert.Contains("secure", attributes);
        Assert.Contains("httponly", attributes);
        Assert.Contains("samesite=strict", attributes);
        Assert.DoesNotContain(attributes, a => a.StartsWith("domain=", StringComparison.Ordinal));
    }

    private sealed record ProblemBody(string? Type, string? Title, int? Status, string? Detail);

    private static async Task<ProblemBody> ReadProblemAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<ProblemBody>())!;

    private static async Task<IReadOnlyList<string>> ReadErrorsAsync(HttpResponseMessage response, string field)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        if (!json.RootElement.TryGetProperty("errors", out var errors))
        {
            return [];
        }

        return errors.EnumerateObject()
            .Where(p => string.Equals(p.Name, field, StringComparison.OrdinalIgnoreCase))
            .SelectMany(p => p.Value.EnumerateArray().Select(e => e.GetString() ?? string.Empty))
            .ToList();
    }

    /// <summary>
    /// Middleware só de teste, depois de todo o pipeline (portanto depois da autenticação e da política
    /// de autorização): devolve o <see cref="ICurrentUser.UserId"/> visto pela aplicação.
    /// </summary>
    private sealed class CurrentUserProbeStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            next(app);
            app.Use(async (context, nextMiddleware) =>
            {
                if (context.Request.Path.Equals(CurrentUserProbePath, StringComparison.OrdinalIgnoreCase))
                {
                    var currentUser = context.RequestServices.GetRequiredService<ICurrentUser>();
                    await context.Response.WriteAsync(currentUser.UserId?.ToString() ?? "anonimo");
                    return;
                }

                await nextMiddleware(context);
            });
        };
    }
}
