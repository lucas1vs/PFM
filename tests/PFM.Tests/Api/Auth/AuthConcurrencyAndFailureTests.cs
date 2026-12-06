using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PFM.API.Controllers;
using PFM.Infrastructure.Identity;
using PFM.Infrastructure.Persistence;
using PFM.Tests.Infrastructure;

namespace PFM.Tests.Api.Auth;

/// <summary>
/// Concorrência no bloqueio (tentativas em paralelo não podem se perder) e falhas do Identity que não podem
/// passar em silêncio: troca do SecurityStamp no logout, contagem de tentativas e confirmação de e-mail.
/// API e banco reais (Testcontainers).
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class AuthConcurrencyAndFailureTests(SqlServerFixture database) : IDisposable
{
    private const string WrongPassword = "Errada@123";

    private readonly List<IDisposable> _disposables = [];

    public void Dispose()
    {
        foreach (var disposable in _disposables)
        {
            disposable.Dispose();
        }
    }

    // ---------- C2: contagem de tentativas atômica ----------

    [Fact]
    public async Task AccessFailed_EmParaleloComDadosAntigos_NaoPerdeNenhumIncremento()
    {
        var factory = CreateFactory();
        var email = await RegisterConfirmedAsync(factory);

        // Todos carregam o usuário ANTES de qualquer gravação (a situação de requisições simultâneas).
        // No UserManager padrão só uma gravaria; as outras falhariam por concorrência e a tentativa se perderia.
        var results = await FailInParallelWithStaleUsersAsync(factory, email, 4);

        Assert.All(results, r => Assert.True(r.Succeeded));
        var user = await LoadUserAsync(factory, email);
        Assert.Equal(4, user.AccessFailedCount);
        Assert.Null(user.LockoutEnd);
    }

    [Fact]
    public async Task AccessFailed_EmParaleloAlemDoLimite_BloqueiaEContaORestante()
    {
        var factory = CreateFactory();
        var email = await RegisterConfirmedAsync(factory);

        await FailInParallelWithStaleUsersAsync(factory, email, 7);

        // 5 tentativas bloqueiam e zeram a contagem; as 2 restantes voltam a contar.
        var user = await LoadUserAsync(factory, email);
        Assert.Equal(2, user.AccessFailedCount);
        Assert.InRange(user.LockoutEnd!.Value - DateTimeOffset.UtcNow, TimeSpan.FromMinutes(13), TimeSpan.FromMinutes(15.5));
    }

    [Fact]
    public async Task AccessFailed_TrocaOConcurrencyStamp_GravacaoAntigaNaoApagaOBloqueio()
    {
        var factory = CreateFactory();
        var email = await RegisterConfirmedAsync(factory);
        await FailInParallelWithStaleUsersAsync(factory, email, 4);

        // Uma requisição com a senha certa carregou o usuário (contagem 4) e vai zerar a contagem...
        using var slowScope = factory.Services.CreateScope();
        var slowUsers = slowScope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var staleUser = (await slowUsers.FindByEmailAsync(email))!;

        // ...mas antes disso a 5ª tentativa errada bloqueia a conta.
        await FailInParallelWithStaleUsersAsync(factory, email, 1);

        var reset = await slowUsers.ResetAccessFailedCountAsync(staleUser);

        Assert.True(AppUserManager.IsConcurrencyFailure(reset));
        Assert.NotNull((await LoadUserAsync(factory, email)).LockoutEnd);
    }

    [Fact]
    public async Task Login_SenhasErradasEmParalelo_BloqueiamAConta()
    {
        var factory = CreateFactory();
        var email = await RegisterConfirmedAsync(factory);

        var sessions = Enumerable.Range(0, 5).Select(_ => Track(factory.CreateSession())).ToList();
        await Task.WhenAll(sessions.Select(s => s.RefreshCsrfAsync()));

        var responses = await Task.WhenAll(sessions.Select(s => s.LoginAsync(email, WrongPassword)));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode));
        await AssertLockedOutAsync(factory, email);

        using var session = Track(factory.CreateSession());
        await session.RefreshCsrfAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, (await session.LoginAsync(email, ApiSession.StrongPassword)).StatusCode);
        Assert.Empty(factory.Emails.For(email, CapturingEmailSender.LoginCodePurpose));
    }

    [Fact]
    public async Task ConfirmarEmail_CodigosErradosEmParalelo_BloqueiamAConta()
    {
        var factory = CreateFactory();
        var email = ApiSession.NewEmail();
        using (var session = factory.CreateSession())
        {
            await session.RefreshCsrfAsync();
            (await session.RegisterAsync("Usuário de Teste", email, ApiSession.StrongPassword)).EnsureSuccessStatusCode();
        }

        var right = factory.Emails.LastCode(email, CapturingEmailSender.ConfirmationPurpose);
        var wrong = right == "000000" ? "111111" : "000000";
        var sessions = Enumerable.Range(0, 5).Select(_ => Track(factory.CreateSession())).ToList();
        await Task.WhenAll(sessions.Select(s => s.RefreshCsrfAsync()));

        var responses = await Task.WhenAll(sessions.Select(s => s.ConfirmEmailAsync(email, wrong)));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode));
        await AssertLockedOutAsync(factory, email);
        Assert.Equal(HttpStatusCode.BadRequest, (await sessions[0].ConfirmEmailAsync(email, right)).StatusCode);
    }

    // ---------- C1: logout e SecurityStamp ----------

    [Fact]
    public async Task UpdateSecurityStamp_RegistroAlteradoEmParalelo_TentaDeNovoETroca()
    {
        var factory = CreateFactory();
        var email = await RegisterConfirmedAsync(factory);

        using var scope = factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var staleUser = (await users.FindByEmailAsync(email))!;
        var oldStamp = staleUser.SecurityStamp;

        // Outra requisição altera o registro (troca o ConcurrencyStamp) depois que o logout carregou o usuário.
        await FailInParallelWithStaleUsersAsync(factory, email, 1);

        var result = await users.UpdateSecurityStampAsync(staleUser);

        Assert.True(result.Succeeded);
        var stored = await LoadUserAsync(factory, email);
        Assert.NotEqual(oldStamp, stored.SecurityStamp);
        Assert.Equal(1, stored.AccessFailedCount); // a tentativa errada em paralelo não foi apagada
    }

    [Theory]
    [InlineData(StampFailure.ReturnsFailure)]
    [InlineData(StampFailure.Throws)]
    public async Task Logout_TrocaDoSecurityStampFalha_Da500EncerraSoEstaSessaoENaoAfirmaRevogacao(StampFailure failure)
    {
        var faults = new UserManagerFaults();
        var factory = CreateFactory(faults);
        using var notebook = Track(factory.CreateSession());
        using var phone = Track(factory.CreateSession());
        var email = await notebook.RegisterConfirmedAsync();
        await notebook.LoginWithCodeAsync(email);
        await phone.LoginWithCodeAsync(email);
        faults.SecurityStamp = failure;

        using var logout = await notebook.LogoutAsync();

        Assert.Equal(HttpStatusCode.InternalServerError, logout.StatusCode);
        Assert.Equal("application/problem+json", logout.Content.Headers.ContentType?.MediaType);
        var problem = await logout.Content.ReadFromJsonAsync<ProblemBody>();
        Assert.Equal(AuthController.SessionsNotRevokedTitle, problem!.Title);
        Assert.Equal(AuthController.SessionsNotRevokedMessage, problem.Detail);

        // Esta sessão foi encerrada (cookie apagado na resposta)...
        Assert.Contains(logout.Headers.GetValues("Set-Cookie"), c => c.StartsWith("__Host-pfm=;", StringComparison.Ordinal));
        Assert.Equal(HttpStatusCode.Unauthorized, (await notebook.MeAsync()).StatusCode);
        // ...e a resposta não mentiu: a outra continua ativa, porque o SecurityStamp não mudou.
        Assert.Equal(HttpStatusCode.OK, (await phone.MeAsync()).StatusCode);

        var logs = factory.Logs.RenderAll();
        Assert.Contains(logs, l => l.Contains("só a sessão atual foi encerrada", StringComparison.Ordinal));
        Assert.DoesNotContain(logs, l => l.Contains("todas as sessões foram revogadas", StringComparison.Ordinal));
        Assert.DoesNotContain(logs, l => l.Contains(UserManagerFaults.SecretMessage, StringComparison.Ordinal));
    }

    // ---------- C4: resultados do Identity conferidos ----------

    [Fact]
    public async Task VerificarCodigo_CodigoCertoMasZerarAContagemFalha_Da401ENaoCriaSessao()
    {
        // O SignInManager zera a contagem depois do código certo. Com o registro alterado por outra requisição
        // (ConcurrencyStamp novo), essa gravação falha: tem que virar 401 genérico, nunca 500 nem sessão.
        var faults = new UserManagerFaults();
        var factory = CreateFactory(faults);
        using var session = Track(factory.CreateSession());
        var email = await session.RegisterConfirmedAsync();
        await session.RefreshCsrfAsync();
        Assert.Equal(HttpStatusCode.Accepted, (await session.LoginAsync(email, ApiSession.StrongPassword)).StatusCode);
        faults.FailResetAccessFailedCount = true;

        using var verify = await session.VerifyAsync(factory.Emails.LastCode(email, CapturingEmailSender.LoginCodePurpose));

        Assert.Equal(HttpStatusCode.Unauthorized, verify.StatusCode);
        Assert.Equal(1, faults.ResetFailuresInjected); // a falha passou mesmo pelo SignInManager
        Assert.DoesNotContain(SetCookies(verify), c => c.StartsWith("__Host-pfm=", StringComparison.Ordinal) && !c.StartsWith("__Host-pfm=;", StringComparison.Ordinal));
        await session.RefreshCsrfAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, (await session.MeAsync()).StatusCode);
    }

    [Fact]
    public async Task Login_DispositivoConfiavelMasZerarAContagemFalha_Da401ENaoCriaSessao()
    {
        // Com dispositivo confiável o SignInManager zera a contagem no próprio login (senha certa, sem código).
        var faults = new UserManagerFaults();
        var factory = CreateFactory(faults);
        string email;
        using (var session = factory.CreateSession())
        {
            email = await session.RegisterConfirmedAsync();
        }

        // Primeiro login (senha + código) marcando o dispositivo como confiável; guarda só o cookie do dispositivo.
        using var raw = Track(factory.CreateRawClient());
        var (csrfCookie, token) = await GetCsrfRawAsync(raw);
        using var first = await PostRawAsync(raw, "/api/v1/auth/login", new { email, password = ApiSession.StrongPassword }, csrfCookie, token);
        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        var pending = CookiePair(first, "__Host-pfm-2fa");
        using var verify = await PostRawAsync(raw, "/api/v1/auth/login/verify",
            new { code = factory.Emails.LastCode(email, CapturingEmailSender.LoginCodePurpose), rememberDevice = true },
            $"{csrfCookie}; {pending}", token);
        Assert.Equal(HttpStatusCode.NoContent, verify.StatusCode);
        var device = CookiePair(verify, "__Host-pfm-device");

        // Navegador novo na mesma máquina: só o cookie do dispositivo. Agora zerar a contagem falha.
        faults.FailResetAccessFailedCount = true;
        (csrfCookie, token) = await GetCsrfRawAsync(raw);
        using var login = await PostRawAsync(raw, "/api/v1/auth/login", new { email, password = ApiSession.StrongPassword },
            $"{csrfCookie}; {device}", token);

        Assert.Equal(HttpStatusCode.Unauthorized, login.StatusCode);
        Assert.Equal(1, faults.ResetFailuresInjected); // a falha passou mesmo pelo SignInManager
        Assert.DoesNotContain(SetCookies(login), c => c.StartsWith("__Host-pfm=", StringComparison.Ordinal) && !c.StartsWith("__Host-pfm=;", StringComparison.Ordinal));
        Assert.Single(factory.Emails.For(email, CapturingEmailSender.LoginCodePurpose)); // nenhum código novo
    }

    [Fact]
    public async Task Login_EmailNaoConfirmado_ZerarAContagemFalha_Da401ENaoEnviaCodigo()
    {
        var faults = new UserManagerFaults { FailResetAccessFailedCount = true };
        var factory = CreateFactory(faults);
        using var session = Track(factory.CreateSession());
        var email = ApiSession.NewEmail();
        await session.RefreshCsrfAsync();
        (await session.RegisterAsync("Usuário de Teste", email, ApiSession.StrongPassword)).EnsureSuccessStatusCode();

        using var login = await session.LoginAsync(email, ApiSession.StrongPassword);

        Assert.Equal(HttpStatusCode.Unauthorized, login.StatusCode);
        Assert.Single(factory.Emails.For(email, CapturingEmailSender.ConfirmationPurpose)); // só o do cadastro
        Assert.Contains(factory.Logs.RenderAll(), l => l.Contains("não foi zerada", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ConfirmarEmail_ZerarAContagemFalha_AindaConfirmaEAtivaOCodigoNoLogin()
    {
        var faults = new UserManagerFaults { FailResetAccessFailedCount = true };
        var factory = CreateFactory(faults);
        using var session = Track(factory.CreateSession());

        var email = await session.RegisterConfirmedAsync();

        var user = await LoadUserAsync(factory, email);
        Assert.True(user.EmailConfirmed);
        Assert.True(user.TwoFactorEnabled);
        Assert.Contains(factory.Logs.RenderAll(), l => l.Contains("não foi zerada após a confirmação", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ConfirmarEmail_ContaAntigaSemCodigoNoLogin_PassaAExigirNoMesmoUpdate()
    {
        var factory = CreateFactory();
        var (email, code) = await CreateLegacyUnconfirmedUserAsync(factory);
        using var session = Track(factory.CreateSession());
        await session.RefreshCsrfAsync();

        Assert.Equal(HttpStatusCode.NoContent, (await session.ConfirmEmailAsync(email, code)).StatusCode);

        var user = await LoadUserAsync(factory, email);
        Assert.True(user.EmailConfirmed);
        Assert.True(user.TwoFactorEnabled);
        Assert.Equal(HttpStatusCode.Accepted, (await session.LoginAsync(email, ApiSession.StrongPassword)).StatusCode);
    }

    [Fact]
    public async Task ConfirmarEmail_ContaAntigaComCodigoErrado_NaoGravaNadaAlemDaTentativa()
    {
        var factory = CreateFactory();
        var (email, code) = await CreateLegacyUnconfirmedUserAsync(factory);
        using var session = Track(factory.CreateSession());
        await session.RefreshCsrfAsync();

        var wrong = code == "000000" ? "111111" : "000000";
        Assert.Equal(HttpStatusCode.BadRequest, (await session.ConfirmEmailAsync(email, wrong)).StatusCode);

        var user = await LoadUserAsync(factory, email);
        Assert.False(user.EmailConfirmed);
        Assert.False(user.TwoFactorEnabled);
        Assert.Equal(1, user.AccessFailedCount);
    }

    [Fact]
    public async Task ConfirmarEmail_RegistroAlteradoUmaVezEmParalelo_TentaDeNovoEConfirma()
    {
        var faults = new UserManagerFaults();
        var factory = CreateFactory(faults);
        var (email, code) = await CreateLegacyUnconfirmedUserAsync(factory);
        using var session = Track(factory.CreateSession());
        await session.RefreshCsrfAsync();
        faults.ConcurrentChangesBeforeUpdate = 1;

        using var confirm = await session.ConfirmEmailAsync(email, code);

        Assert.Equal(HttpStatusCode.NoContent, confirm.StatusCode);
        var user = await LoadUserAsync(factory, email);
        Assert.True(user.EmailConfirmed);
        Assert.True(user.TwoFactorEnabled);
        Assert.Equal(0, user.AccessFailedCount);
    }

    [Fact]
    public async Task ConfirmarEmail_RegistroAlteradoNasDuasGravacoes_Da400ENaoContaComoTentativaErrada()
    {
        var faults = new UserManagerFaults();
        var factory = CreateFactory(faults);
        var (email, code) = await CreateLegacyUnconfirmedUserAsync(factory);
        using var session = Track(factory.CreateSession());
        await session.RefreshCsrfAsync();
        faults.ConcurrentChangesBeforeUpdate = AppUserManager.ConfirmEmailAttempts;

        using var confirm = await session.ConfirmEmailAsync(email, code);

        Assert.Equal(HttpStatusCode.BadRequest, confirm.StatusCode);
        var user = await LoadUserAsync(factory, email);
        Assert.False(user.EmailConfirmed);
        Assert.False(user.TwoFactorEnabled);
        Assert.Equal(0, user.AccessFailedCount); // o código estava certo: não conta como tentativa errada
        Assert.Contains(factory.Logs.RenderAll(), l => l.Contains("Confirmação não gravada", StringComparison.Ordinal));
        Assert.DoesNotContain(factory.Logs.RenderAll(), l => l.Contains("código inválido", StringComparison.Ordinal));

        // Sem concorrência, o mesmo código ainda confirma.
        Assert.Equal(HttpStatusCode.NoContent, (await session.ConfirmEmailAsync(email, code)).StatusCode);
    }

    [Fact]
    public async Task ConfirmEmailAndRequireCode_FalhaDeGravacao_ObjetoRastreadoNaoFicaMarcado()
    {
        var faults = new UserManagerFaults();
        var factory = CreateFactory(faults);
        var (email, code) = await CreateLegacyUnconfirmedUserAsync(factory);
        faults.ConcurrentChangesBeforeUpdate = AppUserManager.ConfirmEmailAttempts;

        using var scope = factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<AppUserManager>();
        var user = (await users.FindByEmailAsync(email))!;

        var result = await users.ConfirmEmailAndRequireCodeAsync(user, code);

        Assert.True(AppUserManager.IsConcurrencyFailure(result));
        Assert.False(user.EmailConfirmed);
        Assert.False(user.TwoFactorEnabled);
        Assert.Equal(EntityState.Unchanged, scope.ServiceProvider.GetRequiredService<AppDbContext>().Entry(user).State);
    }

    [Fact]
    public async Task ConfirmEmailAndRequireCode_CodigoErrado_NaoMarcaNadaNoObjeto()
    {
        var factory = CreateFactory();
        var (email, code) = await CreateLegacyUnconfirmedUserAsync(factory);

        using var scope = factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<AppUserManager>();
        var user = (await users.FindByEmailAsync(email))!;

        var result = await users.ConfirmEmailAndRequireCodeAsync(user, code == "000000" ? "111111" : "000000");

        Assert.Contains(result.Errors, e => e.Code == nameof(IdentityErrorDescriber.InvalidToken));
        Assert.False(user.EmailConfirmed);
        Assert.False(user.TwoFactorEnabled);
        Assert.Equal(EntityState.Unchanged, scope.ServiceProvider.GetRequiredService<AppDbContext>().Entry(user).State);
    }

    [Fact]
    public async Task VerificarCodigo_CodigosErradosEmParalelo_BloqueiamAConta()
    {
        var factory = CreateFactory();
        var email = await RegisterConfirmedAsync(factory);

        // 5 logins pendentes (senha certa), cada um em seu navegador.
        var sessions = Enumerable.Range(0, 5).Select(_ => Track(factory.CreateSession())).ToList();
        foreach (var s in sessions)
        {
            await s.RefreshCsrfAsync();
            Assert.Equal(HttpStatusCode.Accepted, (await s.LoginAsync(email, ApiSession.StrongPassword)).StatusCode);
        }

        var right = factory.Emails.LastCode(email, CapturingEmailSender.LoginCodePurpose);
        var wrong = factory.Emails.AllCodes().Contains("000000") ? "999999" : "000000";

        var responses = await Task.WhenAll(sessions.Select(s => s.VerifyAsync(wrong)));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode));
        await AssertLockedOutAsync(factory, email);
        Assert.Equal(HttpStatusCode.Unauthorized, (await sessions[0].VerifyAsync(right)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await sessions[0].MeAsync()).StatusCode);
    }

    [Fact]
    public async Task ConfirmarEmail_TentativaErradaNaoContabilizada_FalhaERegistraNoLog()
    {
        var faults = new UserManagerFaults { FailAccessFailed = true };
        var factory = CreateFactory(faults);
        using var session = Track(factory.CreateSession());
        var email = ApiSession.NewEmail();
        await session.RefreshCsrfAsync();
        (await session.RegisterAsync("Usuário de Teste", email, ApiSession.StrongPassword)).EnsureSuccessStatusCode();
        var right = factory.Emails.LastCode(email, CapturingEmailSender.ConfirmationPurpose);

        using var confirm = await session.ConfirmEmailAsync(email, right == "000000" ? "111111" : "000000");

        Assert.Equal(HttpStatusCode.BadRequest, confirm.StatusCode);
        Assert.Contains(factory.Logs.RenderAll(), l => l.Contains("não foi contabilizada", StringComparison.Ordinal));
    }

    // ---------- helpers ----------

    private AuthApiFactory CreateFactory(UserManagerFaults? faults = null)
    {
        var factory = new AuthApiFactory(database.ConnectionString, configureServices: faults is null ? null : services =>
        {
            services.AddSingleton(faults);
            // Registrado por último: é o UserManager que o SignInManager e o serviço de autenticação recebem.
            services.AddScoped<UserManager<AppUser>, FaultyUserManager>();
        });
        _disposables.Add(factory);
        return factory;
    }

    private T Track<T>(T disposable) where T : IDisposable
    {
        _disposables.Add(disposable);
        return disposable;
    }

    private async Task<string> RegisterConfirmedAsync(AuthApiFactory factory)
    {
        using var session = factory.CreateSession();
        return await session.RegisterConfirmedAsync();
    }

    /// <summary>
    /// Cada tentativa em seu próprio escopo (como requisições diferentes), todas com o usuário carregado
    /// antes da primeira gravação; depois disparadas juntas.
    /// </summary>
    private static async Task<IdentityResult[]> FailInParallelWithStaleUsersAsync(AuthApiFactory factory, string email, int attempts)
    {
        var scopes = Enumerable.Range(0, attempts).Select(_ => factory.Services.CreateScope()).ToList();
        try
        {
            var loaded = new List<(UserManager<AppUser> Users, AppUser User)>();
            foreach (var scope in scopes)
            {
                var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
                loaded.Add((users, (await users.FindByEmailAsync(email))!));
            }

            return await Task.WhenAll(loaded.Select(l => Task.Run(() => l.Users.AccessFailedAsync(l.User))));
        }
        finally
        {
            scopes.ForEach(s => s.Dispose());
        }
    }

    /// <summary>Lê o usuário direto do banco (contexto novo, sem cache).</summary>
    private static async Task<AppUser> LoadUserAsync(AuthApiFactory factory, string email)
    {
        using var scope = factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        return (await users.FindByEmailAsync(email))!;
    }

    private static async Task AssertLockedOutAsync(AuthApiFactory factory, string email)
    {
        using var scope = factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        Assert.True(await users.IsLockedOutAsync((await users.FindByEmailAsync(email))!));
    }

    /// <summary>Conta criada antes do código por e-mail: não confirmada e sem 2FA. Devolve o código de confirmação.</summary>
    private static async Task<(string Email, string Code)> CreateLegacyUnconfirmedUserAsync(AuthApiFactory factory)
    {
        factory.CreateClient().Dispose(); // sobe a API
        using var scope = factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var email = ApiSession.NewEmail();
        var user = new AppUser { UserName = email, Email = email, DisplayName = "Conta Antiga", TwoFactorEnabled = false };
        Assert.True((await users.CreateAsync(user, ApiSession.StrongPassword)).Succeeded);
        return (email, await users.GenerateEmailConfirmationTokenAsync(user));
    }

    private static async Task<(string Cookie, string Token)> GetCsrfRawAsync(HttpClient raw)
    {
        using var response = await raw.GetAsync("/api/v1/auth/csrf");
        return (CookiePair(response, "__Host-pfm-csrf"), (await response.Content.ReadFromJsonAsync<CsrfTokenResponse>())!.Token);
    }

    private static Task<HttpResponseMessage> PostRawAsync(HttpClient raw, string path, object body, string cookies, string token)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.Add("Cookie", cookies);
        request.Headers.Add("X-CSRF-TOKEN", token);
        return raw.SendAsync(request);
    }

    /// <summary>Par "nome=valor" do Set-Cookie <paramref name="name"/> da resposta.</summary>
    private static string CookiePair(HttpResponseMessage response, string name) =>
        SetCookies(response).Single(c => c.StartsWith(name + "=", StringComparison.Ordinal)).Split(';')[0];

    private static IEnumerable<string> SetCookies(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out var values) ? values : [];

    private sealed record ProblemBody(string? Title, string? Detail, int? Status);
}

public enum StampFailure
{
    None,
    ReturnsFailure,
    Throws,
}

/// <summary>Falhas a simular no <see cref="FaultyUserManager"/>; alteráveis no meio do teste.</summary>
internal sealed class UserManagerFaults
{
    public const string SecretMessage = "detalhe-interno-do-banco";

    public StampFailure SecurityStamp { get; set; }

    public bool FailResetAccessFailedCount { get; set; }

    /// <summary>Quantas vezes a falha de "zerar a contagem" foi de fato acionada.</summary>
    public int ResetFailuresInjected;

    public bool FailAccessFailed { get; set; }

    /// <summary>
    /// Quantas das próximas gravações do usuário (UPDATE com controle de concorrência) encontram o registro já
    /// alterado por "outra requisição": uma alteração real no banco, feita logo antes, que troca o ConcurrencyStamp.
    /// </summary>
    public int ConcurrentChangesBeforeUpdate;
}

/// <summary>O <see cref="AppUserManager"/> real, com falhas injetadas sob demanda.</summary>
internal sealed class FaultyUserManager(
    IUserStore<AppUser> store,
    IOptions<IdentityOptions> optionsAccessor,
    IPasswordHasher<AppUser> passwordHasher,
    IEnumerable<IUserValidator<AppUser>> userValidators,
    IEnumerable<IPasswordValidator<AppUser>> passwordValidators,
    ILookupNormalizer keyNormalizer,
    IdentityErrorDescriber errors,
    IServiceProvider services,
    ILogger<UserManager<AppUser>> logger,
    AppDbContext dbContext,
    UserManagerFaults faults)
    : AppUserManager(store, optionsAccessor, passwordHasher, userValidators, passwordValidators,
        keyNormalizer, errors, services, logger, dbContext)
{
    private readonly AppDbContext _db = dbContext;

    public override Task<IdentityResult> UpdateSecurityStampAsync(AppUser user) => faults.SecurityStamp switch
    {
        StampFailure.ReturnsFailure => Task.FromResult(IdentityResult.Failed(ErrorDescriber.ConcurrencyFailure())),
        StampFailure.Throws => throw new InvalidOperationException(UserManagerFaults.SecretMessage),
        _ => base.UpdateSecurityStampAsync(user),
    };

    public override Task<IdentityResult> ResetAccessFailedCountAsync(AppUser user)
    {
        if (!faults.FailResetAccessFailedCount)
        {
            return base.ResetAccessFailedCountAsync(user);
        }

        Interlocked.Increment(ref faults.ResetFailuresInjected);
        return Task.FromResult(IdentityResult.Failed(ErrorDescriber.ConcurrencyFailure()));
    }

    public override Task<IdentityResult> AccessFailedAsync(AppUser user) => faults.FailAccessFailed
        ? Task.FromResult(IdentityResult.Failed(ErrorDescriber.DefaultError()))
        : base.AccessFailedAsync(user);

    protected override async Task<IdentityResult> UpdateUserAsync(AppUser user)
    {
        if (Interlocked.Decrement(ref faults.ConcurrentChangesBeforeUpdate) >= 0)
        {
            await _db.Users.Where(u => u.Id == user.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(u => u.ConcurrencyStamp, Guid.NewGuid().ToString()));
        }
        else
        {
            Interlocked.Exchange(ref faults.ConcurrentChangesBeforeUpdate, 0);
        }

        return await base.UpdateUserAsync(user);
    }
}
