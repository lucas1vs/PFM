using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using PFM.API.Controllers;
using PFM.Tests.Infrastructure;

namespace PFM.Tests.Api.Auth;

/// <summary>
/// C6 (tempo mínimo de resposta no reenvio de confirmação) e C12 (limite por usuário no reenvio de códigos),
/// pela API real com banco real (Testcontainers).
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class CodeResendAndTimingTests(SqlServerFixture database) : IDisposable
{
    private const int MinimumMilliseconds = 800;

    private readonly List<IDisposable> _disposables = [];

    public void Dispose()
    {
        foreach (var disposable in _disposables)
        {
            disposable.Dispose();
        }
    }

    // ---------- C6 ----------

    [Fact]
    public async Task ReenviarConfirmacao_EmailInexistenteEContaPendente_RespondemNoMesmoTempoMinimo()
    {
        // O tempo medido é só o da requisição: o envio (lento, como um SMTP real) acontece depois, pela Outbox.
        var factory = CreateFactory(new Dictionary<string, string?>
        {
            ["Authentication:ResendConfirmationMinimumMilliseconds"] = MinimumMilliseconds.ToString(),
        });
        using var session = Track(factory.CreateSession());
        var pending = ApiSession.NewEmail();
        await session.RefreshCsrfAsync();
        (await session.RegisterAsync("Usuário de Teste", pending, ApiSession.StrongPassword)).EnsureSuccessStatusCode();
        factory.Emails.SendDelay = TimeSpan.FromMilliseconds(300);
        factory.DeliverAfterRequests = false;

        var (unknownStatus, unknownTime) = await TimedResendAsync(session, ApiSession.NewEmail());
        var (pendingStatus, pendingTime) = await TimedResendAsync(session, pending);

        Assert.Equal(HttpStatusCode.Accepted, unknownStatus);
        Assert.Equal(HttpStatusCode.Accepted, pendingStatus);
        Assert.True(unknownTime >= TimeSpan.FromMilliseconds(MinimumMilliseconds), $"inexistente: {unknownTime}");
        Assert.True(pendingTime >= TimeSpan.FromMilliseconds(MinimumMilliseconds), $"pendente: {pendingTime}");
        Assert.True((unknownTime - pendingTime).Duration() < TimeSpan.FromMilliseconds(400), $"{unknownTime} x {pendingTime}");
        await factory.DeliverEmailsAsync();
        Assert.Equal(2, factory.Emails.For(pending, CapturingEmailSender.ConfirmationPurpose).Count); // o reenvio aconteceu
    }

    // ---------- C12 ----------

    [Fact]
    public async Task ReenviarConfirmacao_MenosDe60sDepoisDoCadastro_Responde202SemNovoEmail()
    {
        var factory = CreateFactory(RealResendLimits);
        using var session = Track(factory.CreateSession());
        var email = ApiSession.NewEmail();
        await session.RefreshCsrfAsync();
        (await session.RegisterAsync("Usuário de Teste", email, ApiSession.StrongPassword)).EnsureSuccessStatusCode();

        using var limited = await session.ResendConfirmationAsync(email);
        using var unknown = await session.ResendConfirmationAsync(ApiSession.NewEmail());

        // Resposta neutra: igual à de um e-mail qualquer.
        Assert.Equal(HttpStatusCode.Accepted, limited.StatusCode);
        Assert.Equal(await unknown.Content.ReadAsStringAsync(), await limited.Content.ReadAsStringAsync());
        Assert.Single(factory.Emails.For(email, CapturingEmailSender.ConfirmationPurpose)); // só o do cadastro
        Assert.Contains(factory.Logs.RenderAll(), l => l.Contains("Reenvio de confirmação limitado", StringComparison.Ordinal));

        // O código do cadastro continua valendo.
        Assert.Equal(HttpStatusCode.NoContent,
            (await session.ConfirmEmailAsync(email, factory.Emails.LastCode(email, CapturingEmailSender.ConfirmationPurpose))).StatusCode);
    }

    [Fact]
    public async Task ReenviarCodigoDeLogin_MenosDe60sDepoisDoLogin_Responde202SemNovoEmail()
    {
        var factory = CreateFactory(RealResendLimits);
        using var session = Track(factory.CreateSession());
        var email = await session.RegisterConfirmedAsync();
        await session.RefreshCsrfAsync();
        Assert.Equal(HttpStatusCode.Accepted, (await session.LoginAsync(email, ApiSession.StrongPassword)).StatusCode);

        using var resend = await session.ResendLoginCodeAsync();

        Assert.Equal(HttpStatusCode.Accepted, resend.StatusCode);
        Assert.Equal(AuthController.LoginCodeSentMessage, (await resend.Content.ReadFromJsonAsync<MessageResponse>())!.Message);
        Assert.Single(factory.Emails.For(email, CapturingEmailSender.LoginCodePurpose));

        // O código enviado no login continua valendo.
        Assert.Equal(HttpStatusCode.NoContent,
            (await session.VerifyAsync(factory.Emails.LastCode(email, CapturingEmailSender.LoginCodePurpose))).StatusCode);
    }

    [Fact]
    public async Task ReenviarCodigoDeLogin_LimiteEhPorUsuarioENaoPorSessao()
    {
        // Duas sessões (dois navegadores) com login pendente do MESMO usuário dividem o limite.
        var factory = CreateFactory(RealResendLimits);
        using var first = Track(factory.CreateSession());
        using var second = Track(factory.CreateSession());
        var email = await first.RegisterConfirmedAsync();
        foreach (var session in new[] { first, second })
        {
            await session.RefreshCsrfAsync();
            Assert.Equal(HttpStatusCode.Accepted, (await session.LoginAsync(email, ApiSession.StrongPassword)).StatusCode);
        }

        Assert.Equal(HttpStatusCode.Accepted, (await second.ResendLoginCodeAsync()).StatusCode);

        Assert.Equal(2, factory.Emails.For(email, CapturingEmailSender.LoginCodePurpose).Count); // só os 2 logins
    }

    // ---------- Cadastro repetido (correção pós-revisão) ----------

    [Fact]
    public async Task CadastroRepetido_ContaPendente_NaoMandaCodigoAlemDoLimite()
    {
        var factory = CreateFactory(RealResendLimits);
        using var session = Track(factory.CreateSession());
        var email = ApiSession.NewEmail();
        await session.RefreshCsrfAsync();
        (await session.RegisterAsync("Usuário de Teste", email, ApiSession.StrongPassword)).EnsureSuccessStatusCode();

        // Cadastro repetido e reenvio logo depois: nenhum dos dois manda outro código.
        using var repeated = await session.RegisterAsync("Outro Nome", email, ApiSession.StrongPassword);
        using var resend = await session.ResendConfirmationAsync(email);

        Assert.Equal(HttpStatusCode.Accepted, repeated.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, resend.StatusCode);
        Assert.Single(factory.Emails.For(email, CapturingEmailSender.ConfirmationPurpose));
        Assert.Contains(factory.Logs.RenderAll(), l => l.Contains("E-mail do cadastro repetido limitado", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CadastroRepetido_ContaPendente_NaoContornaOLimiteDoReenvio()
    {
        // Antes da correção, cadastrar de novo mandava código sem passar pelo limite: 6 cadastros = 6 e-mails.
        var factory = CreateFactory(new Dictionary<string, string?>
        {
            ["Authentication:CodeResend:MinIntervalSeconds"] = "0",
            ["Authentication:CodeResend:MaxPerHour"] = "3",
        });
        using var session = Track(factory.CreateSession());
        var email = ApiSession.NewEmail();
        await session.RefreshCsrfAsync();

        for (var i = 0; i < 6; i++)
        {
            Assert.Equal(HttpStatusCode.Accepted, (await session.RegisterAsync("Usuário de Teste", email, ApiSession.StrongPassword)).StatusCode);
        }

        Assert.Equal(3, factory.Emails.For(email, CapturingEmailSender.ConfirmationPurpose).Count);
    }

    [Fact]
    public async Task CadastroRepetido_ContaConfirmada_AvisaODonoNoMaximoDentroDoLimite()
    {
        var factory = CreateFactory(RealResendLimits);
        using var session = Track(factory.CreateSession());
        var email = await session.RegisterConfirmedAsync();

        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(HttpStatusCode.Accepted, (await session.RegisterAsync("Outro Nome", email, ApiSession.StrongPassword)).StatusCode);
        }

        // Só o primeiro aviso sai; os seguintes ficam dentro dos 60 s.
        Assert.Single(factory.Emails.For(email, CapturingEmailSender.RegistrationAttemptPurpose));
        Assert.Single(factory.Emails.For(email, CapturingEmailSender.ConfirmationPurpose)); // o do cadastro original
    }

    [Fact]
    public async Task Cadastro_NovoPendenteConfirmadoELimitado_RespondemNoMesmoTempoMinimo()
    {
        var factory = CreateFactory(new Dictionary<string, string?>(RealResendLimits)
        {
            ["Authentication:RegisterMinimumMilliseconds"] = MinimumMilliseconds.ToString(),
        });
        using var session = Track(factory.CreateSession());
        var pending = ApiSession.NewEmail();
        await session.RefreshCsrfAsync();
        (await session.RegisterAsync("Usuário de Teste", pending, ApiSession.StrongPassword)).EnsureSuccessStatusCode();
        var confirmed = await session.RegisterConfirmedAsync();
        factory.Emails.SendDelay = TimeSpan.FromMilliseconds(300); // SMTP lento: não pode aparecer no tempo da resposta
        factory.DeliverAfterRequests = false;

        var timings = new Dictionary<string, TimeSpan>
        {
            ["novo (envia)"] = await TimedRegisterAsync(session, ApiSession.NewEmail()),
            ["pendente (limitado, não envia)"] = await TimedRegisterAsync(session, pending),
            ["confirmado (envia aviso)"] = await TimedRegisterAsync(session, confirmed),
            ["confirmado (limitado, não envia)"] = await TimedRegisterAsync(session, confirmed),
        };

        var report = string.Join("; ", timings.Select(t => $"{t.Key}: {t.Value.TotalMilliseconds:F0} ms"));
        Assert.All(timings.Values, t => Assert.True(t >= TimeSpan.FromMilliseconds(MinimumMilliseconds), report));
        Assert.True(timings.Values.Max() - timings.Values.Min() < TimeSpan.FromMilliseconds(400), report);
        await factory.DeliverEmailsAsync();
        Assert.Single(factory.Emails.For(confirmed, CapturingEmailSender.RegistrationAttemptPurpose));
    }

    private static async Task<TimeSpan> TimedRegisterAsync(ApiSession session, string email)
    {
        var stopwatch = Stopwatch.StartNew();
        using var response = await session.RegisterAsync("Usuário de Teste", email, ApiSession.StrongPassword);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        return stopwatch.Elapsed;
    }

    private static readonly Dictionary<string, string?> RealResendLimits = new()
    {
        ["Authentication:CodeResend:MinIntervalSeconds"] = "60",
        ["Authentication:CodeResend:MaxPerHour"] = "5",
    };

    private AuthApiFactory CreateFactory(IReadOnlyDictionary<string, string?> settings)
    {
        var factory = new AuthApiFactory(database.ConnectionString, settings: settings);
        _disposables.Add(factory);
        return factory;
    }

    private T Track<T>(T disposable) where T : IDisposable
    {
        _disposables.Add(disposable);
        return disposable;
    }

    private static async Task<(HttpStatusCode Status, TimeSpan Elapsed)> TimedResendAsync(ApiSession session, string email)
    {
        var stopwatch = Stopwatch.StartNew();
        using var response = await session.ResendConfirmationAsync(email);
        return (response.StatusCode, stopwatch.Elapsed);
    }
}
