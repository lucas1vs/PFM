using System.Net;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PFM.Application.Common.Email;
using PFM.Infrastructure.Email.Outbox;
using PFM.Infrastructure.Identity;
using PFM.Infrastructure.Persistence;
using PFM.Tests.Api.Auth;

namespace PFM.Tests.Infrastructure;

/// <summary>
/// O login pendente e o e-mail com o código só valem para o estado de segurança em que a senha foi conferida. Como em
/// <see cref="PasswordResetOutboxTests"/>, os códigos são os de verdade, conferidos pelo Identity e pela API.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class LoginCodeOutboxTests(SqlServerFixture database) : IDisposable
{
    private const string ChangedPassword = "Trocada@Senha2";

    // A reserva padrão (5 min) dura tanto quanto o código. Uma menor permite reprocessar antes de a mensagem vencer.
    private static readonly EmailOutboxOptions ShortLease = new() { LeaseSeconds = 30 };

    private readonly List<IDisposable> _disposables = [];
    private readonly ManualClock _clock = new();

    public void Dispose()
    {
        foreach (var disposable in Enumerable.Reverse(_disposables))
        {
            disposable.Dispose();
        }
    }

    // ---------- Mensagem na Outbox ----------

    [Fact]
    public async Task ContaSemAlteracao_NovaTentativaDeEnvioGeraCodigoQueFunciona()
    {
        var login = await StartLoginAsync();
        login.Factory.Emails.FailWith = _ => new TimeoutException();
        await ProcessAsync(login.Factory);
        login.Factory.Emails.FailWith = null;
        _clock.Now += TimeSpan.FromSeconds(31);

        await ProcessAsync(login.Factory);

        Assert.Equal((EmailOutboxStatus.Sent, 2, null), await StateAsync(login.MessageId));
        Assert.Equal(HttpStatusCode.NoContent, await VerifyAsync(login.Session, login.LastCode));
    }

    [Fact]
    public async Task SenhaTrocadaAntesDoEnvio_MensagemEhDescartada_ENovoLoginFunciona()
    {
        var login = await StartLoginAsync();
        await ChangePasswordAsync(login);

        await ProcessAsync(login.Factory);

        await AssertDiscardedAsync(login, attempts: 1, codeEmails: 0);

        // O login seguinte, com a senha nova, recebe o código e entra normalmente.
        login.Factory.DeliverAfterRequests = true;
        await login.Session.LoginWithCodeAsync(login.Email, password: ChangedPassword);
        Assert.Equal(HttpStatusCode.OK, (await login.Session.MeAsync()).StatusCode);
    }

    [Fact]
    public async Task SmtpAceitaMasOEnviadoNaoEhGravado_DepoisDaTrocaNaoSaiOutroCodigo()
    {
        var faults = new SaveFaults();
        var login = await StartLoginAsync(services =>
            services.ConfigureDbContext<AppDbContext>(options => options.AddInterceptors(faults)));
        faults.FailSent = EmailOutboxProcessor.SaveResultAttempts;
        await ProcessAsync(login.Factory, ShortLease);
        Assert.Equal((EmailOutboxStatus.Processing, 1, null), await StateAsync(login.MessageId));
        var code = login.LastCode;
        Assert.True(await IsValidCodeAsync(login, code));

        await ChangePasswordAsync(login);
        _clock.Now += TimeSpan.FromSeconds(31);
        await ProcessAsync(login.Factory, ShortLease);

        await AssertDiscardedAsync(login, attempts: 2, codeEmails: 1);
        await AssertCodeIsUselessAsync(login, code);
    }

    [Fact]
    public async Task EmailEntregueMasContadoComoFalha_SecurityStampTrocado_NovaTentativaNaoGeraOutro()
    {
        var login = await StartLoginAsync();
        var delivered = new List<EmailMessage>();
        login.Factory.Emails.FailWith = message =>
        {
            if (message.Purpose != AuthEmails.LoginCodePurpose || message.To != login.Email)
            {
                return null;
            }

            delivered.Add(message); // chegou ao dono, mas a resposta do servidor se perdeu
            return new TimeoutException();
        };
        await ProcessAsync(login.Factory);
        Assert.Equal((EmailOutboxStatus.Pending, 1, "TimeoutException"), await StateAsync(login.MessageId));

        // Sem trocar a senha: é o que um logout em outro dispositivo faz.
        using (var scope = login.Factory.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<AppUserManager>();
            Assert.True((await users.UpdateSecurityStampAsync((await users.FindByEmailAsync(login.Email))!)).Succeeded);
        }

        _clock.Now += TimeSpan.FromSeconds(31);
        await ProcessAsync(login.Factory);

        Assert.Single(delivered);
        await AssertDiscardedAsync(login, attempts: 2, codeEmails: 0);
    }

    [Fact]
    public async Task MensagemSemVersaoRegistrada_EhDescartada()
    {
        var login = await StartLoginAsync();
        Guid legacyId;
        await using (var context = database.CreateContext(null))
        {
            var userId = (await context.EmailOutbox.SingleAsync(m => m.Id == login.MessageId)).UserId;
            var legacy = EmailOutboxMessage.Create(userId, login.Email, AuthEmails.LoginCodePurpose, _clock.Now, TimeSpan.FromMinutes(5));
            context.Add(legacy);
            await context.SaveChangesAsync();
            legacyId = legacy.Id;
        }

        await ProcessAsync(login.Factory);

        Assert.Equal((EmailOutboxStatus.Failed, 1, EmailOutboxProcessor.NotApplicableError), await StateAsync(legacyId));
        Assert.Single(login.Factory.Emails.For(login.Email, AuthEmails.LoginCodePurpose));
    }

    // ---------- Login pendente (cookie) ----------
    // Quem invalida o cookie é o próprio Identity (que grava e confere o SecurityStamp nele; visto na versão 11.0.1). A proteção da Outbox
    // depende disso, então estes testes avisam se uma atualização mudar o comportamento.

    [Fact]
    public async Task LoginPendente_DepoisDaTrocaDeSenha_NaoConsegueReenvio()
    {
        // Sem isto, o reenvio criaria uma mensagem com a versão NOVA para um login feito com a senha antiga.
        var login = await StartLoginAsync();
        await ChangePasswordAsync(login);

        using var response = await login.Session.ResendLoginCodeAsync();

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        await using var context = database.CreateContext(null);
        Assert.Equal(1, await context.EmailOutbox.CountAsync(m => m.Recipient == login.Email && m.Purpose == AuthEmails.LoginCodePurpose));
    }

    [Fact]
    public async Task LoginPendente_DepoisDaTrocaDeSenha_NaoEntraNemComCodigoValido()
    {
        var old = await StartLoginAsync();
        await ChangePasswordAsync(old);

        // O dono entra com a senha nova, e o código dele é válido para a conta.
        old.Factory.DeliverAfterRequests = true;
        var owner = Track(old.Factory.CreateSession());
        await owner.RefreshCsrfAsync();
        using var response = await owner.LoginAsync(old.Email, ChangedPassword);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var code = old.LastCode;
        Assert.True(await IsValidCodeAsync(old, code));

        // Só o login feito com a senha atual pode usá-lo.
        Assert.Equal(HttpStatusCode.Unauthorized, await VerifyAsync(old.Session, code));
        Assert.Equal(HttpStatusCode.NoContent, await VerifyAsync(owner, code));
    }

    [Fact]
    public async Task LoginPendente_SemAlteracao_ReenvioContinuaFuncionando()
    {
        var login = await StartLoginAsync();
        login.Factory.DeliverAfterRequests = true;

        using var response = await login.Session.ResendLoginCodeAsync();

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, await VerifyAsync(login.Session, login.LastCode));
    }

    // ---------- Concorrência ----------

    [Fact]
    public async Task SenhaTrocadaEntreAConferenciaEOCodigo_CodigoSaiInvalido()
    {
        var race = new Race();
        var login = await StartLoginAsync(services =>
        {
            services.AddSingleton(race);
            services.AddTransient<RacingCodeProvider>();
            services.Configure<IdentityOptions>(options =>
                options.Tokens.ProviderMap[TokenOptions.DefaultEmailProvider] = new TokenProviderDescriptor(typeof(RacingCodeProvider)));
        });
        race.BeforeGenerate = user => user.Email == login.Email ? ChangePasswordAsync(login) : Task.CompletedTask;

        await ProcessAsync(login.Factory);

        Assert.True(race.Happened);
        await AssertCodeIsUselessAsync(login, login.LastCode);
    }

    [Fact]
    public async Task SenhaTrocadaDuranteOEnvio_CodigoEntregueNaoFunciona()
    {
        var login = await StartLoginAsync();
        login.Factory.Emails.FailWith = message =>
        {
            if (message.To == login.Email && message.Purpose == AuthEmails.LoginCodePurpose)
            {
                ChangePasswordAsync(login).GetAwaiter().GetResult();
            }

            return null;
        };

        await ProcessAsync(login.Factory);

        await AssertCodeIsUselessAsync(login, login.LastCode);
    }

    [Fact]
    public async Task ProcessamentoETrocaEmParalelo_NuncaSobraCodigoValido()
    {
        for (var i = 0; i < 8; i++)
        {
            var login = await StartLoginAsync();

            await Task.WhenAll(
                Task.Run(() => ProcessAsync(login.Factory)),
                Task.Run(() => ProcessAsync(login.Factory)),
                Task.Run(() => ChangePasswordAsync(login)));

            var emails = login.Factory.Emails.For(login.Email, AuthEmails.LoginCodePurpose);
            Assert.InRange(emails.Count, 0, 1);
            if (emails.Count == 1)
            {
                await AssertCodeIsUselessAsync(login, login.LastCode);
            }
        }
    }

    // ---------- Apoio ----------

    private sealed record PendingLogin(AuthApiFactory Factory, ApiSession Session, string Email, Guid MessageId)
    {
        public string LastCode => Factory.Emails.LastCode(Email, AuthEmails.LoginCodePurpose);
    }

    /// <summary>Conta confirmada, senha certa informada, e o e-mail com o código ainda pendente na Outbox.</summary>
    private async Task<PendingLogin> StartLoginAsync(Action<IServiceCollection>? configureServices = null)
    {
        var factory = Track(new AuthApiFactory(database.ConnectionString, configureServices: configureServices));
        var session = Track(factory.CreateSession());
        var email = await session.RegisterConfirmedAsync();
        factory.DeliverAfterRequests = false;
        using var response = await session.LoginAsync(email, ApiSession.StrongPassword);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);

        await using var context = database.CreateContext(null);
        var message = await context.EmailOutbox.SingleAsync(m => m.Recipient == email && m.Purpose == AuthEmails.LoginCodePurpose);
        return new PendingLogin(factory, session, email, message.Id);
    }

    private T Track<T>(T disposable) where T : IDisposable
    {
        _disposables.Add(disposable);
        return disposable;
    }

    private async Task ProcessAsync(AuthApiFactory factory, EmailOutboxOptions? options = null)
    {
        var processor = new EmailOutboxProcessor(
            factory.Services.GetRequiredService<IServiceScopeFactory>(), _clock, Options.Create(options ?? new EmailOutboxOptions()),
            factory.Services.GetRequiredService<ILogger<EmailOutboxProcessor>>());
        while (await processor.ProcessBatchAsync(CancellationToken.None) > 0)
        {
        }
    }

    /// <summary>A troca de senha de quem está logado em outro lugar, com o mesmo método que a API usa.</summary>
    private static async Task ChangePasswordAsync(PendingLogin login)
    {
        using var scope = login.Factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<AppUserManager>();
        var user = (await users.FindByEmailAsync(login.Email))!;
        Assert.True((await users.ChangePasswordIfNotLockedOutAsync(user, ApiSession.StrongPassword, ChangedPassword)).Succeeded);
    }

    private static async Task<HttpStatusCode> VerifyAsync(ApiSession session, string code)
    {
        using var response = await session.VerifyAsync(code);
        return response.StatusCode;
    }

    /// <summary>Pergunta ao Identity se o código vale para a conta como ela está agora, sem depender do cookie.</summary>
    private static async Task<bool> IsValidCodeAsync(PendingLogin login, string code)
    {
        using var scope = login.Factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<AppUserManager>();
        return await users.VerifyTwoFactorTokenAsync(
            (await users.FindByEmailAsync(login.Email))!, TokenOptions.DefaultEmailProvider, code);
    }

    private static async Task AssertCodeIsUselessAsync(PendingLogin login, string code)
    {
        Assert.False(await IsValidCodeAsync(login, code));
        Assert.Equal(HttpStatusCode.Unauthorized, await VerifyAsync(login.Session, code));
    }

    private async Task AssertDiscardedAsync(PendingLogin login, int attempts, int codeEmails)
    {
        Assert.Equal((EmailOutboxStatus.Failed, attempts, EmailOutboxProcessor.NotApplicableError), await StateAsync(login.MessageId));
        Assert.Equal(codeEmails, login.Factory.Emails.For(login.Email, AuthEmails.LoginCodePurpose).Count);
    }

    private async Task<(EmailOutboxStatus, int, string?)> StateAsync(Guid messageId)
    {
        await using var context = database.CreateContext(null);
        var message = await context.EmailOutbox.SingleAsync(m => m.Id == messageId);
        return (message.Status, message.Attempts, message.LastError);
    }

    private sealed class Race
    {
        public Func<AppUser, Task>? BeforeGenerate { get; set; }

        public bool Happened { get; set; }
    }

    /// <summary>O provedor de verdade, com uma pausa logo antes de o código ser gerado.</summary>
    private sealed class RacingCodeProvider(Race race) : EmailTokenProvider<AppUser>
    {
        public override async Task<string> GenerateAsync(string purpose, UserManager<AppUser> manager, AppUser user)
        {
            if (race.BeforeGenerate is { } hook)
            {
                await hook(user);
                race.Happened = true;
            }

            return await base.GenerateAsync(purpose, manager, user);
        }
    }
}
