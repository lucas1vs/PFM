using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PFM.API.Controllers;
using PFM.Infrastructure.Email.Outbox;
using PFM.Infrastructure.Identity;
using PFM.Infrastructure.Persistence;
using PFM.Tests.Infrastructure;

namespace PFM.Tests.Api.Auth;

/// <summary>Recuperação e troca de senha de ponta a ponta: API e banco reais (Testcontainers).</summary>
[Collection(SqlServerCollection.Name)]
public sealed class PasswordEndpointsTests(SqlServerFixture database) : IDisposable
{
    private const string NewPassword = "Nova@Senha2";
    private const string WrongPassword = "Errada@123";

    private readonly List<IDisposable> _disposables = [];

    public void Dispose()
    {
        foreach (var disposable in Enumerable.Reverse(_disposables))
        {
            disposable.Dispose();
        }
    }

    // ---------- Recuperação ----------

    [Fact]
    public async Task Recuperacao_FluxoCompleto_TrocaASenhaEAvisaODono()
    {
        var (factory, session, email) = await RegisteredAsync();

        using var forgot = await session.ForgotPasswordAsync($"  {email.ToUpperInvariant()} ");
        Assert.Equal(HttpStatusCode.Accepted, forgot.StatusCode);
        using var reset = await session.ResetPasswordAsync(email, $" {factory.Emails.LastResetToken(email)}\n", NewPassword);

        Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await session.MeAsync()).StatusCode); // não faz login
        Assert.Equal(HttpStatusCode.Unauthorized, (await session.LoginAsync(email, ApiSession.StrongPassword)).StatusCode);
        await session.LoginWithCodeAsync(email, password: NewPassword);
        Assert.Equal(HttpStatusCode.OK, (await session.MeAsync()).StatusCode);
        Assert.Single(factory.Emails.For(email, CapturingEmailSender.PasswordChangedPurpose));
    }

    [Fact]
    public async Task PedirRecuperacao_ContaConfirmadaPendenteOuInexistente_TemAMesmaResposta()
    {
        var (factory, session, confirmed) = await RegisteredAsync();
        var pending = ApiSession.NewEmail();
        (await session.RegisterAsync("Maria", pending, ApiSession.StrongPassword)).EnsureSuccessStatusCode();
        var unknown = ApiSession.NewEmail();

        var responses = new List<string>();
        foreach (var email in new[] { confirmed, pending, unknown })
        {
            using var response = await session.ForgotPasswordAsync(email);
            responses.Add($"{(int)response.StatusCode} {response.Content.Headers.ContentType} {await response.Content.ReadAsStringAsync()}");
        }

        Assert.StartsWith("202", Assert.Single(responses.Distinct()), StringComparison.Ordinal);
        Assert.Single(factory.Emails.For(confirmed, CapturingEmailSender.PasswordResetPurpose));
        Assert.Empty(factory.Emails.For(pending, CapturingEmailSender.PasswordResetPurpose));
        Assert.Empty(factory.Emails.For(unknown));
    }

    [Fact]
    public async Task PedirRecuperacao_ComOuSemConta_RespeitaOTempoMinimo()
    {
        var (factory, session, email) = await RegisteredAsync(new() { ["Authentication:ForgotPasswordMinimumMilliseconds"] = "700" });
        factory.DeliverAfterRequests = false;

        foreach (var address in new[] { email, ApiSession.NewEmail() })
        {
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            using var response = await session.ForgotPasswordAsync(address);
            Assert.InRange(stopwatch.Elapsed, TimeSpan.FromMilliseconds(690), TimeSpan.FromMilliseconds(2000));
        }
    }

    [Fact]
    public async Task RedefinirSenha_TokenInvalidoOuEmailInexistente_TemAMesmaResposta()
    {
        var (factory, session, email) = await RegisteredAsync();
        await session.ForgotPasswordAsync(email);
        var token = factory.Emails.LastResetToken(email);

        using var wrongToken = await session.ResetPasswordAsync(email, "token-inventado", NewPassword);
        using var unknownEmail = await session.ResetPasswordAsync(ApiSession.NewEmail(), token, NewPassword);

        Assert.Equal(HttpStatusCode.BadRequest, wrongToken.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, unknownEmail.StatusCode);
        Assert.Equal(AuthController.InvalidResetTokenMessage, await DetailAsync(wrongToken));
        Assert.Equal(AuthController.InvalidResetTokenMessage, await DetailAsync(unknownEmail));
        Assert.Empty(factory.PwnedPasswords.Requests.Skip(1)); // só a consulta do cadastro: sem token válido, nada é consultado
        await session.LoginWithCodeAsync(email); // a senha continua a mesma
    }

    [Fact]
    public async Task RedefinirSenha_TokenDeOutroUsuario_EhRecusado()
    {
        var (factory, session, alice) = await RegisteredAsync();
        var bob = await session.RegisterConfirmedAsync("Bob");
        await session.ForgotPasswordAsync(alice);

        using var response = await session.ResetPasswordAsync(bob, factory.Emails.LastResetToken(alice), NewPassword);

        Assert.Equal(AuthController.InvalidResetTokenMessage, await DetailAsync(response));
    }

    [Fact]
    public async Task RedefinirSenha_TokenVencido_EhRecusado()
    {
        var (factory, session, email) = await RegisteredAsync(configureServices: services =>
            services.Configure<DataProtectionTokenProviderOptions>(options => options.TokenLifespan = TimeSpan.FromMilliseconds(1)));
        await session.ForgotPasswordAsync(email);
        await Task.Delay(50);

        using var response = await session.ResetPasswordAsync(email, factory.Emails.LastResetToken(email), NewPassword);

        Assert.Equal(AuthController.InvalidResetTokenMessage, await DetailAsync(response));
    }

    [Fact]
    public async Task TokenDeRecuperacao_ValePor30Minutos()
    {
        var (factory, _, _) = await RegisteredAsync();

        Assert.Equal(TimeSpan.FromMinutes(30),
            factory.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<DataProtectionTokenProviderOptions>>().Value.TokenLifespan);
    }

    [Fact]
    public async Task RedefinirSenha_TokenReutilizado_EhRecusado_InclusiveOsOutrosPedidos()
    {
        var (factory, session, email) = await RegisteredAsync();
        await session.ForgotPasswordAsync(email);
        var first = factory.Emails.LastResetToken(email);
        await session.ForgotPasswordAsync(email);
        var second = factory.Emails.LastResetToken(email);
        Assert.Equal(HttpStatusCode.NoContent, (await session.ResetPasswordAsync(email, first, NewPassword)).StatusCode);

        foreach (var token in new[] { first, second })
        {
            using var response = await session.ResetPasswordAsync(email, token, "Terceira@Senha3");
            Assert.Equal(AuthController.InvalidResetTokenMessage, await DetailAsync(response));
        }

        await session.LoginWithCodeAsync(email, password: NewPassword);
    }

    [Fact]
    public async Task RedefinirSenha_MesmoTokenEmParalelo_SoUmaTroca()
    {
        var (factory, session, email) = await RegisteredAsync();
        await session.ForgotPasswordAsync(email);
        var token = factory.Emails.LastResetToken(email);
        var passwords = Enumerable.Range(0, 5).Select(i => $"Paralela@{i}abc").ToArray();

        var responses = await Task.WhenAll(passwords.Select(p => session.ResetPasswordAsync(email, token, p)));

        var winner = Assert.Single(passwords, p => responses[Array.IndexOf(passwords, p)].StatusCode == HttpStatusCode.NoContent);
        Assert.Equal(4, responses.Count(r => r.StatusCode == HttpStatusCode.BadRequest));
        Assert.Single(factory.Emails.For(email, CapturingEmailSender.PasswordChangedPurpose));
        await session.LoginWithCodeAsync(email, password: winner);
    }

    [Fact]
    public async Task RedefinirSenha_FracaOuVazada_EhRecusadaEOTokenContinuaValendo()
    {
        var (factory, session, email) = await RegisteredAsync();
        await session.ForgotPasswordAsync(email);
        var token = factory.Emails.LastResetToken(email);

        using var weak = await session.ResetPasswordAsync(email, token, "semmaiuscula1!");
        factory.PwnedPasswords.Breach("Vazada@Senha1");
        using var breached = await session.ResetPasswordAsync(email, token, "Vazada@Senha1");

        Assert.Contains("maiúscula", Assert.Single(await ErrorsAsync(weak, "NewPassword")));
        Assert.Equal(BreachedPasswordValidator.ErrorMessage, Assert.Single(await ErrorsAsync(breached, "NewPassword")));
        Assert.Empty(factory.Emails.For(email, CapturingEmailSender.PasswordChangedPurpose));
        Assert.Equal(HttpStatusCode.NoContent, (await session.ResetPasswordAsync(email, token, NewPassword)).StatusCode);
    }

    [Fact]
    public async Task RedefinirSenha_DerrubaSessoesEDispositivosConfiaveis()
    {
        var (factory, notebook, email) = await RegisteredAsync();
        await notebook.LoginWithCodeAsync(email, rememberDevice: true);
        var anonymous = Track(factory.CreateSession());
        await anonymous.RefreshCsrfAsync();
        await anonymous.ForgotPasswordAsync(email);

        Assert.Equal(HttpStatusCode.NoContent,
            (await anonymous.ResetPasswordAsync(email, factory.Emails.LastResetToken(email), NewPassword)).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await notebook.MeAsync()).StatusCode);
        await notebook.RefreshCsrfAsync();
        using var login = await notebook.LoginAsync(email, NewPassword);
        Assert.Equal(HttpStatusCode.Accepted, login.StatusCode); // pede o código de novo: o dispositivo não é mais confiável
    }

    [Fact]
    public async Task RedefinirSenha_ContaBloqueada_Desbloqueia()
    {
        var (factory, session, email) = await RegisteredAsync();
        for (var i = 0; i < 5; i++)
        {
            await session.LoginAsync(email, WrongPassword);
        }

        Assert.NotNull((await LoadUserAsync(factory, email)).LockoutEnd);
        await session.ForgotPasswordAsync(email);
        await session.ResetPasswordAsync(email, factory.Emails.LastResetToken(email), NewPassword);

        await session.LoginWithCodeAsync(email, password: NewPassword);
    }

    [Fact]
    public async Task RedefinirSenha_TokenErradoEmContaBloqueada_NaoDesbloqueia()
    {
        var (factory, session, email) = await RegisteredAsync();
        for (var i = 0; i < 5; i++)
        {
            await session.LoginAsync(email, WrongPassword);
        }

        await session.ResetPasswordAsync(email, "token-inventado", NewPassword);

        Assert.NotNull((await LoadUserAsync(factory, email)).LockoutEnd);
    }

    [Fact]
    public async Task PedirRecuperacao_Repetida_RespeitaOLimitePorUsuarioEPorIp()
    {
        var (factory, session, email) = await RegisteredAsync(new()
        {
            ["Authentication:CodeResend:MinIntervalSeconds"] = "60",
            ["Authentication:CodeResend:MaxPerHour"] = "5",
        }, resendPermitLimit: 3);

        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(HttpStatusCode.Accepted, (await session.ForgotPasswordAsync(email)).StatusCode);
        }

        Assert.Single(factory.Emails.For(email, CapturingEmailSender.PasswordResetPurpose)); // por usuário: 1 a cada 60 s
        Assert.Equal(HttpStatusCode.TooManyRequests, (await session.ForgotPasswordAsync(email)).StatusCode); // por IP
    }

    [Fact]
    public async Task TentativasRepetidas_DeRedefinirETrocar_Dao429()
    {
        var factory = CreateFactory(verifyPermitLimit: 3);
        var session = Track(factory.CreateSession());
        await session.RegisterAndLoginAsync(); // usa 2 (confirmação e código)

        Assert.Equal(HttpStatusCode.BadRequest, (await session.ResetPasswordAsync(ApiSession.NewEmail(), "x", NewPassword)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await session.ResetPasswordAsync(ApiSession.NewEmail(), "x", NewPassword)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await session.ChangePasswordAsync(WrongPassword, NewPassword)).StatusCode);
    }

    // ---------- Troca ----------

    [Fact]
    public async Task TrocarSenha_MantemASessaoAtualEDerrubaAsOutrasEOsDispositivos()
    {
        var (factory, notebook, email) = await RegisteredAsync();
        var phone = Track(factory.CreateSession());
        await notebook.LoginWithCodeAsync(email, rememberDevice: true);
        await phone.LoginWithCodeAsync(email, rememberDevice: true);

        using var change = await notebook.ChangePasswordAsync(ApiSession.StrongPassword, NewPassword);

        Assert.Equal(HttpStatusCode.NoContent, change.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await notebook.MeAsync()).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await phone.MeAsync()).StatusCode);
        Assert.Single(factory.Emails.For(email, CapturingEmailSender.PasswordChangedPurpose));

        // O mesmo token CSRF continua valendo na sessão atual, e nenhum dos dois dispositivos é mais confiável.
        Assert.Equal(HttpStatusCode.NoContent, (await notebook.LogoutAsync()).StatusCode);
        foreach (var session in new[] { notebook, phone })
        {
            await session.RefreshCsrfAsync();
            Assert.Equal(HttpStatusCode.Accepted, (await session.LoginAsync(email, NewPassword)).StatusCode);
        }
    }

    [Fact]
    public async Task TrocarSenha_CookieCopiadoAntesDaTroca_DeixaDeValer()
    {
        var (factory, session, email) = await RegisteredAsync();
        await session.LoginWithCodeAsync(email);
        using var renewed = await session.ChangePasswordAsync(ApiSession.StrongPassword, NewPassword);
        var copied = renewed.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("__Host-pfm=", StringComparison.Ordinal)).Split(';')[0];
        using var raw = factory.CreateRawClient();
        Assert.Equal(HttpStatusCode.OK, await MeWithCookieAsync(raw, copied));

        await session.ChangePasswordAsync(NewPassword, "Terceira@Senha3");

        Assert.Equal(HttpStatusCode.Unauthorized, await MeWithCookieAsync(raw, copied));
    }

    [Fact]
    public async Task TrocarSenha_SenhaAtualErrada_ContaParaOBloqueio()
    {
        var (factory, session, email) = await RegisteredAsync();
        await session.LoginWithCodeAsync(email);

        for (var i = 0; i < 5; i++)
        {
            using var wrong = await session.ChangePasswordAsync(WrongPassword, NewPassword);
            Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
            Assert.Equal(AuthController.WrongCurrentPasswordMessage, Assert.Single(await ErrorsAsync(wrong, "CurrentPassword")));
        }

        // Bloqueada: nem a senha certa troca, com a mesma resposta.
        using var right = await session.ChangePasswordAsync(ApiSession.StrongPassword, NewPassword);
        Assert.Equal(AuthController.WrongCurrentPasswordMessage, Assert.Single(await ErrorsAsync(right, "CurrentPassword")));
        var user = await LoadUserAsync(factory, email);
        Assert.NotNull(user.LockoutEnd);
        Assert.Empty(factory.Emails.For(email, CapturingEmailSender.PasswordChangedPurpose));
    }

    [Fact]
    public async Task TrocarSenha_NovaForaDaPoliticaVazadaOuIgual_EhRecusada()
    {
        var (factory, session, email) = await RegisteredAsync();
        await session.LoginWithCodeAsync(email);
        factory.PwnedPasswords.Breach("Vazada@Senha1");

        using var weak = await session.ChangePasswordAsync(ApiSession.StrongPassword, "Curta1!");
        using var breached = await session.ChangePasswordAsync(ApiSession.StrongPassword, "Vazada@Senha1");
        using var same = await session.ChangePasswordAsync(ApiSession.StrongPassword, ApiSession.StrongPassword);

        Assert.Contains("8 e 128", Assert.Single(await ErrorsAsync(weak, "NewPassword")));
        Assert.Equal(BreachedPasswordValidator.ErrorMessage, Assert.Single(await ErrorsAsync(breached, "NewPassword")));
        Assert.Contains("diferente", Assert.Single(await ErrorsAsync(same, "NewPassword")));
        Assert.Equal(HttpStatusCode.OK, (await session.MeAsync()).StatusCode);
        Assert.Equal(0, (await LoadUserAsync(factory, email)).AccessFailedCount);
    }

    [Fact]
    public async Task TrocarSenha_SemLoginOuSemCsrf_EhRecusada()
    {
        var (_, session, email) = await RegisteredAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, (await session.ChangePasswordAsync(ApiSession.StrongPassword, NewPassword)).StatusCode);

        await session.LoginWithCodeAsync(email);
        session.Client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        Assert.Equal(HttpStatusCode.BadRequest, (await session.ChangePasswordAsync(ApiSession.StrongPassword, NewPassword)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await session.ForgotPasswordAsync(email)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await session.ResetPasswordAsync(email, "x", NewPassword)).StatusCode);
    }

    [Fact]
    public async Task TrocarSenha_RegistroAlteradoEmParalelo_TentaDeNovoSemNovaConsultaExterna()
    {
        var faults = new UserManagerFaults();
        var (factory, session, email) = await RegisteredAsync(configureServices: services => UseFaults(services, faults));
        await session.LoginWithCodeAsync(email);
        var before = factory.PwnedPasswords.Requests.Count;
        faults.ConcurrentChangesBeforeUpdate = 1;

        using var change = await session.ChangePasswordAsync(ApiSession.StrongPassword, NewPassword);

        Assert.Equal(HttpStatusCode.NoContent, change.StatusCode);
        Assert.Equal(before + 1, factory.PwnedPasswords.Requests.Count);
        Assert.Single(factory.Emails.For(email, CapturingEmailSender.PasswordChangedPurpose));
    }

    [Fact]
    public async Task TrocarSenha_NaoGravada_Da409SemAvisoNemMudanca()
    {
        // Atomicidade: a senha não foi gravada, então o aviso também não.
        var faults = new UserManagerFaults();
        var (factory, session, email) = await RegisteredAsync(configureServices: services => UseFaults(services, faults));
        await session.LoginWithCodeAsync(email);
        faults.ConcurrentChangesBeforeUpdate = AppUserManager.PasswordUpdateAttempts;

        using var change = await session.ChangePasswordAsync(ApiSession.StrongPassword, NewPassword);

        Assert.Equal(HttpStatusCode.Conflict, change.StatusCode);
        var user = await LoadUserAsync(factory, email);
        await using (var context = database.CreateContext(null))
        {
            Assert.False(await context.EmailOutbox.AnyAsync(m => m.UserId == user.Id && m.Purpose == AuthEmails.PasswordChangedPurpose));
        }

        Assert.Equal(HttpStatusCode.OK, (await session.MeAsync()).StatusCode);
        await session.LogoutAsync();
        await session.LoginWithCodeAsync(email); // a senha antiga continua valendo
    }

    // ---------- Cadastro ----------

    [Fact]
    public async Task Cadastro_SenhaVazada_EhRecusadaSemCriarConta()
    {
        var factory = CreateFactory();
        var session = Track(factory.CreateSession());
        await session.RefreshCsrfAsync();
        factory.PwnedPasswords.Breach(ApiSession.StrongPassword);
        var email = ApiSession.NewEmail();

        using var response = await session.RegisterAsync("Maria", email, ApiSession.StrongPassword);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(BreachedPasswordValidator.ErrorMessage, Assert.Single(await ErrorsAsync(response, "Password")));
        await using var context = database.CreateContext(null);
        Assert.False(await context.Users.AnyAsync(u => u.Email == email));
        Assert.Empty(factory.Emails.For(email));
    }

    [Fact]
    public async Task Cadastro_ServicoDeSenhasForaDoAr_ContinuaFuncionando()
    {
        var factory = CreateFactory();
        var session = Track(factory.CreateSession());
        factory.PwnedPasswords.StatusCode = HttpStatusCode.ServiceUnavailable;

        await session.RegisterAndLoginAsync();

        Assert.Equal(HttpStatusCode.OK, (await session.MeAsync()).StatusCode);
    }

    [Fact]
    public async Task Cadastro_MesmoEmailEmParalelo_SempreRespondeIgualECriaUmaConta()
    {
        // Os dois passam pela checagem antes de qualquer um gravar; o índice único recusa o segundo.
        var saves = new SaveInterceptor();
        var factory = CreateFactory(configureServices: services =>
            services.ConfigureDbContext<AppDbContext>(options => options.AddInterceptors(saves)));
        factory.DeliverAfterRequests = false;
        var sessions = Enumerable.Range(0, 2).Select(_ => Track(factory.CreateSession())).ToList();
        await Task.WhenAll(sessions.Select(s => s.RefreshCsrfAsync()));
        var email = ApiSession.NewEmail();
        saves.HoldNext(2);

        var responses = await Task.WhenAll(sessions.Select(s => s.RegisterAsync("Maria", email, ApiSession.StrongPassword)));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.Accepted, r.StatusCode));
        await using var context = database.CreateContext(null);
        Assert.Equal(1, await context.Users.CountAsync(u => u.Email == email));
        Assert.DoesNotContain(factory.Logs.RenderAll(), l => l.Contains(email, StringComparison.OrdinalIgnoreCase));
    }

    // ---------- Logs ----------

    [Fact]
    public async Task Logs_NuncaTemTokenSenhaNemEmail()
    {
        var (factory, session, email) = await RegisteredAsync();
        await session.ForgotPasswordAsync(email);
        var token = factory.Emails.LastResetToken(email);
        await session.ResetPasswordAsync(email, "token-inventado", NewPassword);
        await session.ResetPasswordAsync(email, token, NewPassword);
        await session.ResetPasswordAsync(email, token, NewPassword);
        await session.LoginWithCodeAsync(email, password: NewPassword);
        await session.ChangePasswordAsync(WrongPassword, "Terceira@Senha3");
        await session.ChangePasswordAsync(NewPassword, "Terceira@Senha3");

        var logs = factory.Logs.RenderAll();
        Assert.Contains(logs, l => l.Contains("alterada", StringComparison.Ordinal));
        foreach (var secret in new[] { token, "token-inventado", NewPassword, WrongPassword, "Terceira@Senha3", ApiSession.StrongPassword, email })
        {
            Assert.DoesNotContain(logs, l => l.Contains(secret, StringComparison.OrdinalIgnoreCase));
        }
    }

    // ---------- Apoio ----------

    private static void UseFaults(IServiceCollection services, UserManagerFaults faults)
    {
        services.AddSingleton(faults);
        services.AddScoped<UserManager<AppUser>, FaultyUserManager>();
    }

    private AuthApiFactory CreateFactory(
        IReadOnlyDictionary<string, string?>? settings = null,
        Action<IServiceCollection>? configureServices = null,
        int resendPermitLimit = 1_000,
        int verifyPermitLimit = 1_000) => Track(new AuthApiFactory(database.ConnectionString, configureServices: configureServices,
            verifyPermitLimit: verifyPermitLimit, resendPermitLimit: resendPermitLimit, settings: settings));

    /// <summary>Conta confirmada, sem login, com token CSRF válido.</summary>
    private async Task<(AuthApiFactory Factory, ApiSession Session, string Email)> RegisteredAsync(
        Dictionary<string, string?>? settings = null, Action<IServiceCollection>? configureServices = null, int resendPermitLimit = 1_000)
    {
        var factory = CreateFactory(settings, configureServices, resendPermitLimit);
        var session = Track(factory.CreateSession());
        return (factory, session, await session.RegisterConfirmedAsync());
    }

    private T Track<T>(T disposable) where T : IDisposable
    {
        _disposables.Add(disposable);
        return disposable;
    }

    private static async Task<AppUser> LoadUserAsync(AuthApiFactory factory, string email)
    {
        using var scope = factory.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>().FindByEmailAsync(email))!;
    }

    private static async Task<HttpStatusCode> MeWithCookieAsync(HttpClient raw, string cookie)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/me");
        request.Headers.Add("Cookie", cookie);
        using var response = await raw.SendAsync(request);
        return response.StatusCode;
    }

    private static async Task<string?> DetailAsync(HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("detail").GetString();
    }

    private static async Task<string[]> ErrorsAsync(HttpResponseMessage response, string field)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("errors").GetProperty(field).EnumerateArray().Select(e => e.GetString()!).ToArray();
    }
}
