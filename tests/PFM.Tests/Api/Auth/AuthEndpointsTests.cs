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
    public async Task Fluxo_CadastroConfirmacaoLoginComCodigoMeLogout_FuncionaDePontaAPonta()
    {
        var factory = CreateFactory();
        using var session = factory.CreateSession();
        var email = ApiSession.NewEmail();

        await session.RefreshCsrfAsync();
        using var register = await session.RegisterAsync("  Maria Souza  ", email, ApiSession.StrongPassword);
        Assert.Equal(HttpStatusCode.Accepted, register.StatusCode);

        // Cadastro não faz login automático e envia o código de confirmação, chamando o usuário pelo nome.
        Assert.Equal(HttpStatusCode.Unauthorized, (await session.MeAsync()).StatusCode);
        var confirmationEmail = Assert.Single(factory.Emails.For(email, CapturingEmailSender.ConfirmationPurpose));
        Assert.Contains("Maria Souza", confirmationEmail.TextBody);

        using var confirm = await session.ConfirmEmailAsync(email, factory.Emails.LastCode(email, CapturingEmailSender.ConfirmationPurpose));
        Assert.Equal(HttpStatusCode.NoContent, confirm.StatusCode);

        // Senha certa: ainda não há sessão, só o código enviado por e-mail.
        using var login = await session.LoginAsync(email, ApiSession.StrongPassword);
        Assert.Equal(HttpStatusCode.Accepted, login.StatusCode);
        var pending = await login.Content.ReadFromJsonAsync<LoginCodeResponse>();
        Assert.True(pending!.RequiresCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await session.MeAsync()).StatusCode);

        using var verify = await session.VerifyAsync(factory.Emails.LastCode(email, CapturingEmailSender.LoginCodePurpose));
        Assert.Equal(HttpStatusCode.NoContent, verify.StatusCode);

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
    public async Task Login_ComEmailEmOutraCaixa_PedeOCodigo()
    {
        var factory = CreateFactory();
        using var session = factory.CreateSession();
        var email = await session.RegisterConfirmedAsync(email: $"Maria.{Guid.NewGuid():N}@Example.com");

        using var login = await session.LoginAsync("  " + email.ToUpperInvariant() + " ", ApiSession.StrongPassword);

        Assert.Equal(HttpStatusCode.Accepted, login.StatusCode);
    }

    // ---------- Cookie e configuração ----------

    [Fact]
    public async Task Cookies_DeSessaoEDeLoginPendente_TemAtributosSeguros()
    {
        var factory = CreateFactory();
        using var session = factory.CreateSession();
        var email = await session.RegisterConfirmedAsync();

        using var raw = factory.CreateRawClient();
        var login = await LoginRawAsync(raw, factory, email);

        AssertHostOnlySecureCookie(login.PendingSetCookie);
        AssertHostOnlySecureCookie(login.AuthSetCookie);
        // Sem "lembrar de mim": cookie de sessão do navegador (sem Expires/Max-Age).
        Assert.DoesNotContain("expires=", login.AuthSetCookie, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("max-age=", login.AuthSetCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Null(login.DeviceSetCookie);
        AssertHostOnlySecureCookie(login.CsrfSetCookie);
    }

    [Fact]
    public async Task Cookies_DispositivoConfiavel_TemAtributosSegurosEExpiraEm30Dias()
    {
        var factory = CreateFactory();
        using var session = factory.CreateSession();
        var email = await session.RegisterConfirmedAsync();

        using var raw = factory.CreateRawClient();
        var login = await LoginRawAsync(raw, factory, email, rememberDevice: true);

        Assert.NotNull(login.DeviceSetCookie);
        AssertHostOnlySecureCookie(login.DeviceSetCookie);
        var expires = login.DeviceSetCookie.Split(';').Select(a => a.Trim())
            .Single(a => a.StartsWith("expires=", StringComparison.OrdinalIgnoreCase))["expires=".Length..];
        var remaining = DateTimeOffset.Parse(expires) - DateTimeOffset.UtcNow;
        Assert.InRange(remaining, TimeSpan.FromDays(29), TimeSpan.FromDays(30));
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
        Assert.True(identity.SignIn.RequireConfirmedEmail);
        Assert.Equal(TokenOptions.DefaultEmailProvider, identity.Tokens.EmailConfirmationTokenProvider);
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
        var email = await session.RegisterConfirmedAsync();

        for (var attempt = 1; attempt <= 5; attempt++)
        {
            using var wrong = await session.LoginAsync(email, "Errada@123");
            Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        }

        using var correct = await session.LoginAsync(email, ApiSession.StrongPassword);
        Assert.Equal(HttpStatusCode.Unauthorized, correct.StatusCode);
        Assert.Equal(AuthController.InvalidCredentialsMessage, (await ReadProblemAsync(correct)).Detail);
        Assert.Empty(factory.Emails.For(email, CapturingEmailSender.LoginCodePurpose));

        await AssertLockedOutFor15MinutesAsync(factory, email);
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
        // Sem sobrescrever: os valores do appsettings.json.
        using var factory = new PfmApiFactory();
        var configuration = factory.Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>();

        Assert.Equal("5", configuration["RateLimiting:Login:PermitLimit"]);
        Assert.Equal("60", configuration["RateLimiting:Login:WindowSeconds"]);
        Assert.Equal("3", configuration["RateLimiting:Register:PermitLimit"]);
        Assert.Equal("600", configuration["RateLimiting:Register:WindowSeconds"]);
        Assert.Equal("5", configuration["RateLimiting:Verify:PermitLimit"]);
        Assert.Equal("60", configuration["RateLimiting:Verify:WindowSeconds"]);
        Assert.Equal("3", configuration["RateLimiting:Resend:PermitLimit"]);
        Assert.Equal("600", configuration["RateLimiting:Resend:WindowSeconds"]);
    }

    // ---------- Mensagens genéricas ----------

    [Fact]
    public async Task Login_EmailInexistenteESenhaErrada_TemAMesmaResposta()
    {
        using var session = CreateFactory().CreateSession();
        var email = await session.RegisterConfirmedAsync();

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
        var factory = CreateFactory();
        using var session = factory.CreateSession();
        var email = ApiSession.NewEmail();
        await session.RefreshCsrfAsync();

        using var first = await session.RegisterAsync("Maria", email, ApiSession.StrongPassword);
        using var duplicate = await session.RegisterAsync("Outra Pessoa", email.ToUpperInvariant(), "Outra@Senha9");

        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        Assert.Equal(first.StatusCode, duplicate.StatusCode);
        Assert.Equal(await first.Content.ReadAsStringAsync(), await duplicate.Content.ReadAsStringAsync());

        // Conta ainda não confirmada: o duplicado só reenvia o código, sempre para a conta original ("Maria").
        var confirmations = factory.Emails.For(email, CapturingEmailSender.ConfirmationPurpose);
        Assert.Equal(2, confirmations.Count);
        Assert.All(confirmations, m => Assert.Contains("Maria", m.TextBody));
        Assert.All(confirmations, m => Assert.DoesNotContain("Outra Pessoa", m.TextBody));

        // A conta original continua com a senha e o nome originais; o duplicado não faz login.
        Assert.Equal(HttpStatusCode.Unauthorized, (await session.MeAsync()).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent,
            (await session.ConfirmEmailAsync(email, factory.Emails.LastCode(email, CapturingEmailSender.ConfirmationPurpose))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await session.LoginAsync(email, "Outra@Senha9")).StatusCode);
        await session.LoginWithCodeAsync(email);
        var profile = await (await session.MeAsync()).Content.ReadFromJsonAsync<UserProfile>();
        Assert.Equal("Maria", profile!.Name);
    }

    [Fact]
    public async Task Cadastro_EmailJaConfirmado_RespondeIgualEAvisaODono()
    {
        var factory = CreateFactory();
        using var session = factory.CreateSession();
        var email = await session.RegisterConfirmedAsync("Maria");

        using var duplicate = await session.RegisterAsync("Invasor", email, "Outra@Senha9");

        Assert.Equal(HttpStatusCode.Accepted, duplicate.StatusCode);
        Assert.Equal(AuthController.RegisterAcceptedMessage,
            (await duplicate.Content.ReadFromJsonAsync<MessageResponse>())!.Message);
        var warning = Assert.Single(factory.Emails.For(email, CapturingEmailSender.RegistrationAttemptPurpose));
        Assert.Contains("Maria", warning.TextBody);
        Assert.DoesNotMatch(@"\b\d{6}\b", warning.TextBody);
    }

    // ---------- Logs ----------

    [Fact]
    public async Task Logs_NuncaContemSenhaEmailNemCodigo()
    {
        var factory = CreateFactory();
        using var session = factory.CreateSession();
        var email = ApiSession.NewEmail();
        const string wrongPassword = "SenhaErrada@987";

        await session.RefreshCsrfAsync();
        await session.RegisterAsync("Maria", email, ApiSession.StrongPassword);
        await session.RegisterAsync("Maria", email, ApiSession.StrongPassword); // duplicado
        await session.LoginAsync(email, ApiSession.StrongPassword); // e-mail não confirmado
        await session.ConfirmEmailAsync(email, "000000"); // código errado
        await session.ConfirmEmailAsync(email, factory.Emails.LastCode(email, CapturingEmailSender.ConfirmationPurpose));
        await session.LoginAsync(email, wrongPassword);
        await session.LoginAsync(ApiSession.NewEmail(), wrongPassword); // inexistente
        await session.LoginAsync(email, ApiSession.StrongPassword);
        await session.VerifyAsync("000000"); // código errado
        await session.ResendLoginCodeAsync();
        await session.VerifyAsync(factory.Emails.LastCode(email, CapturingEmailSender.LoginCodePurpose));

        var codes = factory.Emails.AllCodes();
        Assert.NotEmpty(codes);
        var logs = factory.Logs.RenderAll();
        Assert.NotEmpty(logs);
        Assert.Contains(logs, l => l.Contains("hash", StringComparison.OrdinalIgnoreCase));
        foreach (var line in logs)
        {
            Assert.DoesNotContain(ApiSession.StrongPassword, line, StringComparison.Ordinal);
            Assert.DoesNotContain(wrongPassword, line, StringComparison.Ordinal);
            Assert.DoesNotContain(email, line, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("@example.com", line, StringComparison.OrdinalIgnoreCase);
            Assert.All(codes, code => Assert.DoesNotContain(code, line, StringComparison.Ordinal));
        }
    }

    // ---------- Confirmação de e-mail ----------

    [Fact]
    public async Task Login_SemEmailConfirmado_SenhaCerta_Da403EReenviaOCodigo()
    {
        var factory = CreateFactory();
        using var session = factory.CreateSession();
        var email = ApiSession.NewEmail();
        await session.RefreshCsrfAsync();
        (await session.RegisterAsync("Maria", email, ApiSession.StrongPassword)).EnsureSuccessStatusCode();

        using var login = await session.LoginAsync(email, ApiSession.StrongPassword);

        Assert.Equal(HttpStatusCode.Forbidden, login.StatusCode);
        Assert.Equal(AuthController.EmailNotConfirmedMessage, (await ReadProblemAsync(login)).Detail);
        Assert.Equal(2, factory.Emails.For(email, CapturingEmailSender.ConfirmationPurpose).Count);
        Assert.Empty(factory.Emails.For(email, CapturingEmailSender.LoginCodePurpose));
    }

    [Fact]
    public async Task Login_SemEmailConfirmado_SenhaErrada_DaOMesmo401Generico()
    {
        var factory = CreateFactory();
        using var session = factory.CreateSession();
        var email = ApiSession.NewEmail();
        await session.RefreshCsrfAsync();
        (await session.RegisterAsync("Maria", email, ApiSession.StrongPassword)).EnsureSuccessStatusCode();

        using var login = await session.LoginAsync(email, "Errada@123");

        Assert.Equal(HttpStatusCode.Unauthorized, login.StatusCode);
        Assert.Equal(AuthController.InvalidCredentialsMessage, (await ReadProblemAsync(login)).Detail);
        Assert.Single(factory.Emails.For(email, CapturingEmailSender.ConfirmationPurpose)); // só o do cadastro
    }

    [Fact]
    public async Task ConfirmarEmail_CodigoErrado_Da400EOCodigoCertoAindaFunciona()
    {
        var factory = CreateFactory();
        using var session = factory.CreateSession();
        var email = ApiSession.NewEmail();
        await session.RefreshCsrfAsync();
        (await session.RegisterAsync("Maria", email, ApiSession.StrongPassword)).EnsureSuccessStatusCode();
        var code = factory.Emails.LastCode(email, CapturingEmailSender.ConfirmationPurpose);

        using var wrong = await session.ConfirmEmailAsync(email, code == "123456" ? "654321" : "123456");
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        Assert.Equal(AuthController.InvalidCodeMessage, (await ReadProblemAsync(wrong)).Detail);

        Assert.Equal(HttpStatusCode.NoContent, (await session.ConfirmEmailAsync(email, code)).StatusCode);
        // Depois de confirmado, o mesmo código não serve de novo.
        Assert.Equal(HttpStatusCode.BadRequest, (await session.ConfirmEmailAsync(email, code)).StatusCode);
    }

    [Fact]
    public async Task ConfirmarEmail_EmailInexistenteECodigoErrado_TemAMesmaResposta()
    {
        var factory = CreateFactory();
        using var session = factory.CreateSession();
        var email = ApiSession.NewEmail();
        await session.RefreshCsrfAsync();
        (await session.RegisterAsync("Maria", email, ApiSession.StrongPassword)).EnsureSuccessStatusCode();

        using var unknown = await session.ConfirmEmailAsync(ApiSession.NewEmail(), "123456");
        using var wrong = await session.ConfirmEmailAsync(email, "000000");

        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        var a = await ReadProblemAsync(unknown);
        var b = await ReadProblemAsync(wrong);
        Assert.Equal((a.Title, a.Detail, a.Status), (b.Title, b.Detail, b.Status));
    }

    [Fact]
    public async Task ConfirmarEmail_CincoCodigosErrados_BloqueiaAConta()
    {
        var factory = CreateFactory();
        using var session = factory.CreateSession();
        var email = ApiSession.NewEmail();
        await session.RefreshCsrfAsync();
        (await session.RegisterAsync("Maria", email, ApiSession.StrongPassword)).EnsureSuccessStatusCode();
        var code = factory.Emails.LastCode(email, CapturingEmailSender.ConfirmationPurpose);
        var wrongCode = code == "000000" ? "111111" : "000000";

        for (var attempt = 1; attempt <= 5; attempt++)
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await session.ConfirmEmailAsync(email, wrongCode)).StatusCode);
        }

        // Bloqueada: nem o código certo funciona.
        Assert.Equal(HttpStatusCode.BadRequest, (await session.ConfirmEmailAsync(email, code)).StatusCode);
        await AssertLockedOutFor15MinutesAsync(factory, email);
    }

    [Theory]
    [InlineData("")]
    [InlineData("12345")]
    [InlineData("1234567")]
    [InlineData("12a456")]
    public async Task ConfirmarEmail_CodigoMalFormado_Da400DeValidacao(string code)
    {
        using var session = CreateFactory().CreateSession();
        await session.RefreshCsrfAsync();

        using var response = await session.ConfirmEmailAsync(ApiSession.NewEmail(), code);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.NotEmpty(await ReadErrorsAsync(response, "Code"));
    }

    [Fact]
    public async Task ReenviarConfirmacao_MesmaRespostaParaQualquerEmail_ESoEnviaParaContaPendente()
    {
        var factory = CreateFactory();
        using var session = factory.CreateSession();
        var pending = ApiSession.NewEmail();
        await session.RefreshCsrfAsync();
        (await session.RegisterAsync("Maria", pending, ApiSession.StrongPassword)).EnsureSuccessStatusCode();
        var confirmed = await session.RegisterConfirmedAsync();
        var unknown = ApiSession.NewEmail();

        var responses = new List<string>();
        foreach (var email in new[] { pending, confirmed, unknown })
        {
            using var response = await session.ResendConfirmationAsync(email);
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            responses.Add(await response.Content.ReadAsStringAsync());
        }

        Assert.Single(responses.Distinct());
        Assert.Equal(2, factory.Emails.For(pending, CapturingEmailSender.ConfirmationPurpose).Count);
        Assert.Single(factory.Emails.For(confirmed, CapturingEmailSender.ConfirmationPurpose));
        Assert.Empty(factory.Emails.For(unknown));
    }

    [Fact]
    public async Task ReenviarConfirmacao_AcimaDoLimite_Retorna429()
    {
        using var session = CreateFactory(resendPermitLimit: 1).CreateSession();
        await session.RefreshCsrfAsync();

        Assert.Equal(HttpStatusCode.Accepted, (await session.ResendConfirmationAsync(ApiSession.NewEmail())).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await session.ResendConfirmationAsync(ApiSession.NewEmail())).StatusCode);
    }

    // ---------- Código no login (2FA por e-mail) ----------

    [Fact]
    public async Task VerificarCodigo_Errado_Da401EOCodigoCertoAindaFunciona()
    {
        var factory = CreateFactory();
        using var session = factory.CreateSession();
        var email = await session.RegisterConfirmedAsync();
        await session.RefreshCsrfAsync();
        Assert.Equal(HttpStatusCode.Accepted, (await session.LoginAsync(email, ApiSession.StrongPassword)).StatusCode);
        var code = factory.Emails.LastCode(email, CapturingEmailSender.LoginCodePurpose);

        using var wrong = await session.VerifyAsync(code == "123456" ? "654321" : "123456");
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        Assert.Equal(AuthController.InvalidCodeMessage, (await ReadProblemAsync(wrong)).Detail);
        Assert.Equal(HttpStatusCode.Unauthorized, (await session.MeAsync()).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await session.VerifyAsync(code)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await session.MeAsync()).StatusCode);
    }

    [Fact]
    public async Task VerificarCodigo_SemLoginPendente_Da401()
    {
        using var session = CreateFactory().CreateSession();
        await session.RefreshCsrfAsync();

        using var response = await session.VerifyAsync("123456");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task VerificarCodigo_CodigoDeOutroUsuario_NaoFunciona()
    {
        var factory = CreateFactory();
        using var alice = factory.CreateSession();
        using var bob = factory.CreateSession();
        var aliceEmail = await alice.RegisterConfirmedAsync("Alice");
        var bobEmail = await bob.RegisterConfirmedAsync("Bob");
        await alice.RefreshCsrfAsync();
        await bob.RefreshCsrfAsync();
        await alice.LoginAsync(aliceEmail, ApiSession.StrongPassword);
        await bob.LoginAsync(bobEmail, ApiSession.StrongPassword);

        var aliceCode = factory.Emails.LastCode(aliceEmail, CapturingEmailSender.LoginCodePurpose);
        var bobCode = factory.Emails.LastCode(bobEmail, CapturingEmailSender.LoginCodePurpose);
        if (aliceCode == bobCode)
        {
            return; // coincidência de 1 em 1 milhão: nada a provar nesta execução
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await bob.VerifyAsync(aliceCode)).StatusCode);
    }

    [Fact]
    public async Task VerificarCodigo_CincoErrados_BloqueiaAConta()
    {
        var factory = CreateFactory();
        using var session = factory.CreateSession();
        var email = await session.RegisterConfirmedAsync();
        await session.RefreshCsrfAsync();
        await session.LoginAsync(email, ApiSession.StrongPassword);
        var code = factory.Emails.LastCode(email, CapturingEmailSender.LoginCodePurpose);
        var wrongCode = code == "000000" ? "111111" : "000000";

        for (var attempt = 1; attempt <= 5; attempt++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await session.VerifyAsync(wrongCode)).StatusCode);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await session.VerifyAsync(code)).StatusCode);
        await AssertLockedOutFor15MinutesAsync(factory, email);
    }

    [Fact]
    public async Task VerificarCodigo_AcimaDoLimite_Retorna429()
    {
        using var session = CreateFactory(verifyPermitLimit: 2).CreateSession();
        await session.RefreshCsrfAsync();

        await session.VerifyAsync("123456");
        await session.VerifyAsync("123456");

        Assert.Equal(HttpStatusCode.TooManyRequests, (await session.VerifyAsync("123456")).StatusCode);
    }

    [Fact]
    public async Task ReenviarCodigoDeLogin_EnviaNovoEmail_ESemLoginPendenteDa401()
    {
        var factory = CreateFactory();
        using var session = factory.CreateSession();
        var email = await session.RegisterConfirmedAsync();
        await session.RefreshCsrfAsync();

        Assert.Equal(HttpStatusCode.Unauthorized, (await session.ResendLoginCodeAsync()).StatusCode);

        await session.LoginAsync(email, ApiSession.StrongPassword);
        Assert.Equal(HttpStatusCode.Accepted, (await session.ResendLoginCodeAsync()).StatusCode);
        Assert.Equal(2, factory.Emails.For(email, CapturingEmailSender.LoginCodePurpose).Count);

        Assert.Equal(HttpStatusCode.NoContent,
            (await session.VerifyAsync(factory.Emails.LastCode(email, CapturingEmailSender.LoginCodePurpose))).StatusCode);
    }

    [Fact]
    public async Task ReenviarCodigoDeLogin_AcimaDoLimite_Retorna429()
    {
        var factory = CreateFactory(resendPermitLimit: 1);
        using var session = factory.CreateSession();
        var email = await session.RegisterConfirmedAsync();
        await session.RefreshCsrfAsync();
        await session.LoginAsync(email, ApiSession.StrongPassword);

        Assert.Equal(HttpStatusCode.Accepted, (await session.ResendLoginCodeAsync()).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await session.ResendLoginCodeAsync()).StatusCode);
    }

    [Fact]
    public async Task DispositivoConfiavel_ProximoLoginNaoPedeCodigo()
    {
        var factory = CreateFactory();
        using var session = factory.CreateSession();
        var email = await session.RegisterConfirmedAsync();
        using var raw = factory.CreateRawClient();
        var first = await LoginRawAsync(raw, factory, email, rememberDevice: true);

        // Novo login no mesmo navegador, sem a sessão anterior: só com o cookie de dispositivo confiável.
        var (csrfCookie, token) = await GetCsrfRawAsync(raw);
        using var login = await PostLoginRawAsync(raw, email, $"{csrfCookie}; {first.DeviceSetCookie!.Split(';')[0]}", token);

        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        Assert.Contains(SetCookies(login), c => c.StartsWith("__Host-pfm=", StringComparison.Ordinal));
        Assert.Single(factory.Emails.For(email, CapturingEmailSender.LoginCodePurpose));
    }

    [Fact]
    public async Task DispositivoConfiavel_DeixaDeValerDepoisDoLogout()
    {
        var factory = CreateFactory();
        using var session = factory.CreateSession();
        var email = await session.RegisterConfirmedAsync();
        await session.LoginWithCodeAsync(email, rememberDevice: true);

        Assert.Equal(HttpStatusCode.NoContent, (await session.LogoutAsync()).StatusCode);

        await session.RefreshCsrfAsync();
        using var login = await session.LoginAsync(email, ApiSession.StrongPassword);
        Assert.Equal(HttpStatusCode.Accepted, login.StatusCode);
    }

    [Fact]
    public async Task DispositivoConfiavel_CookieCopiadoDeixaDeValerDepoisDoLogout()
    {
        var factory = CreateFactory();
        using var session = factory.CreateSession();
        var email = await session.RegisterConfirmedAsync();
        using var raw = factory.CreateRawClient();
        var first = await LoginRawAsync(raw, factory, email, rememberDevice: true);
        var deviceCookie = first.DeviceSetCookie!.Split(';')[0];

        // Com o cookie de dispositivo, o login não pede código...
        var (csrfCookie, token) = await GetCsrfRawAsync(raw);
        Assert.Equal(HttpStatusCode.NoContent, (await PostLoginRawAsync(raw, email, $"{csrfCookie}; {deviceCookie}", token)).StatusCode);

        // ...até o logout (de qualquer sessão) trocar o SecurityStamp.
        var (logoutCsrf, logoutToken) = await GetCsrfRawAsync(raw, first.AuthCookie);
        using var logout = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/logout");
        logout.Headers.Add("Cookie", $"{first.AuthCookie}; {logoutCsrf}");
        logout.Headers.Add("X-CSRF-TOKEN", logoutToken);
        Assert.Equal(HttpStatusCode.NoContent, (await raw.SendAsync(logout)).StatusCode);

        (csrfCookie, token) = await GetCsrfRawAsync(raw);
        Assert.Equal(HttpStatusCode.Accepted, (await PostLoginRawAsync(raw, email, $"{csrfCookie}; {deviceCookie}", token)).StatusCode);
    }

    // ---------- Revogação de sessões (SecurityStamp) ----------

    [Fact]
    public async Task Logout_CookieCopiadoAntesDoLogout_PassaADar401()
    {
        var factory = CreateFactory();
        using var session = factory.CreateSession();
        var email = await session.RegisterConfirmedAsync();
        using var raw = factory.CreateRawClient();

        var authCookie = (await LoginRawAsync(raw, factory, email)).AuthCookie;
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
        using var notebook = factory.CreateSession();
        using var phone = factory.CreateSession();
        var email = await notebook.RegisterConfirmedAsync();
        await notebook.LoginWithCodeAsync(email);
        await phone.LoginWithCodeAsync(email);
        Assert.Equal(HttpStatusCode.OK, (await phone.MeAsync()).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await notebook.LogoutAsync()).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await notebook.MeAsync()).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await phone.MeAsync()).StatusCode);
    }

    [Fact]
    public async Task Logout_DepoisDele_LoginNovoFunciona()
    {
        var factory = CreateFactory();
        using var session = factory.CreateSession();
        var email = await session.RegisterConfirmedAsync();
        await session.LoginWithCodeAsync(email);
        Assert.Equal(HttpStatusCode.NoContent, (await session.LogoutAsync()).StatusCode);

        await session.LoginWithCodeAsync(email);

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
        Action<IServiceCollection>? configureServices = null,
        int verifyPermitLimit = 1_000,
        int resendPermitLimit = 1_000)
    {
        var factory = new AuthApiFactory(
            database.ConnectionString, loginPermitLimit, registerPermitLimit, configureServices, verifyPermitLimit, resendPermitLimit);
        _disposables.Add(factory);
        return factory;
    }

    private static async Task AssertLockedOutFor15MinutesAsync(AuthApiFactory factory, string email)
    {
        using var scope = factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var user = await users.FindByEmailAsync(email);
        Assert.NotNull(user);
        Assert.True(await users.IsLockedOutAsync(user));
        var remaining = user.LockoutEnd!.Value - DateTimeOffset.UtcNow;
        Assert.InRange(remaining, TimeSpan.FromMinutes(14), TimeSpan.FromMinutes(15));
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

    private static Task<HttpResponseMessage> PostLoginRawAsync(HttpClient raw, string email, string cookies, string token)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login")
        {
            Content = JsonContent.Create(new { email, password = ApiSession.StrongPassword }),
        };
        request.Headers.Add("Cookie", cookies);
        request.Headers.Add("X-CSRF-TOKEN", token);
        return raw.SendAsync(request);
    }

    /// <summary>Set-Cookie crus de um login completo (senha + código), sem cookie jar.</summary>
    private sealed record RawLogin(string AuthCookie, string CsrfSetCookie, string PendingSetCookie, string AuthSetCookie, string? DeviceSetCookie);

    /// <summary>Login completo sem cookie jar; <see cref="RawLogin.AuthCookie"/> é o par "nome=valor" (a "cópia").</summary>
    private static async Task<RawLogin> LoginRawAsync(HttpClient raw, AuthApiFactory factory, string email, bool rememberDevice = false)
    {
        using var csrf = await raw.GetAsync("/api/v1/auth/csrf");
        var csrfSetCookie = SetCookies(csrf).Single(c => c.StartsWith("__Host-pfm-csrf=", StringComparison.Ordinal));
        var csrfCookie = csrfSetCookie.Split(';')[0];
        var token = (await csrf.Content.ReadFromJsonAsync<CsrfTokenResponse>())!.Token;

        using var login = await PostLoginRawAsync(raw, email, csrfCookie, token);
        Assert.Equal(HttpStatusCode.Accepted, login.StatusCode);
        var pendingSetCookie = SetCookies(login).Single(c => c.StartsWith("__Host-pfm-2fa=", StringComparison.Ordinal));

        using var verify = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login/verify")
        {
            Content = JsonContent.Create(new
            {
                code = factory.Emails.LastCode(email, CapturingEmailSender.LoginCodePurpose),
                rememberDevice,
            }),
        };
        verify.Headers.Add("Cookie", $"{csrfCookie}; {pendingSetCookie.Split(';')[0]}");
        verify.Headers.Add("X-CSRF-TOKEN", token);
        using var verified = await raw.SendAsync(verify);
        Assert.Equal(HttpStatusCode.NoContent, verified.StatusCode);

        var cookies = SetCookies(verified).ToList();
        var authSetCookie = cookies.Single(c => c.StartsWith("__Host-pfm=", StringComparison.Ordinal));
        var deviceSetCookie = cookies.SingleOrDefault(c => c.StartsWith("__Host-pfm-device=", StringComparison.Ordinal));
        return new RawLogin(authSetCookie.Split(';')[0], csrfSetCookie, pendingSetCookie, authSetCookie, deviceSetCookie);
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
