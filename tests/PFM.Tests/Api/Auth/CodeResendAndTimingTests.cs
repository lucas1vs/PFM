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
        // O envio do e-mail da conta pendente demora (como um SMTP real); o inexistente não envia nada.
        var factory = CreateFactory(new Dictionary<string, string?>
        {
            ["Authentication:ResendConfirmationMinimumMilliseconds"] = MinimumMilliseconds.ToString(),
        });
        using var session = Track(factory.CreateSession());
        var pending = ApiSession.NewEmail();
        await session.RefreshCsrfAsync();
        (await session.RegisterAsync("Usuário de Teste", pending, ApiSession.StrongPassword)).EnsureSuccessStatusCode();
        factory.Emails.SendDelay = TimeSpan.FromMilliseconds(300);

        var (unknownStatus, unknownTime) = await TimedResendAsync(session, ApiSession.NewEmail());
        var (pendingStatus, pendingTime) = await TimedResendAsync(session, pending);

        Assert.Equal(HttpStatusCode.Accepted, unknownStatus);
        Assert.Equal(HttpStatusCode.Accepted, pendingStatus);
        Assert.True(unknownTime >= TimeSpan.FromMilliseconds(MinimumMilliseconds), $"inexistente: {unknownTime}");
        Assert.True(pendingTime >= TimeSpan.FromMilliseconds(MinimumMilliseconds), $"pendente: {pendingTime}");
        Assert.True((unknownTime - pendingTime).Duration() < TimeSpan.FromMilliseconds(400), $"{unknownTime} x {pendingTime}");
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
