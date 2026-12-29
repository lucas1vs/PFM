using System.Net;
using Microsoft.AspNetCore.DataProtection;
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
/// Um pedido de recuperação só vale para o estado de segurança em que a conta estava quando ele foi feito. Os testes usam os
/// tokens de verdade: o que chegou por e-mail é apresentado à API, e a senha que vale é conferida com o Identity.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class PasswordResetOutboxTests(SqlServerFixture database) : IDisposable
{
    private const string ChangedPassword = "Trocada@Senha2";
    private const string AttackerPassword = "Invasor@Senha3";

    private readonly List<IDisposable> _disposables = [];
    private readonly ManualClock _clock = new();

    public void Dispose()
    {
        foreach (var disposable in Enumerable.Reverse(_disposables))
        {
            disposable.Dispose();
        }
    }

    [Fact]
    public async Task ContaSemAlteracao_TokenEhGeradoEFunciona()
    {
        var account = await RequestResetAsync();

        await ProcessAsync(account.Factory);

        Assert.Equal((EmailOutboxStatus.Sent, 1, null), await StateAsync(account.MessageId));
        Assert.Equal(HttpStatusCode.NoContent, await ResetAsync(account, account.LastToken, ChangedPassword));
        await AssertPasswordAsync(account, ChangedPassword);
    }

    [Fact]
    public async Task ReinicioDaApi_PedidoPendenteContinuaValendo()
    {
        var before = await RequestResetAsync();
        var after = before with { Factory = CreateFactory() };
        after = after with { Session = Track(after.Factory.CreateSession()) };
        await after.Session.RefreshCsrfAsync();

        await ProcessAsync(after.Factory);

        Assert.Equal(HttpStatusCode.NoContent, await ResetAsync(after, after.LastToken, ChangedPassword));
    }

    [Fact]
    public async Task SenhaTrocadaAntesDoEnvio_MensagemEhDescartada_ENovoPedidoFunciona()
    {
        var account = await RequestResetAsync();
        await ChangePasswordAsync(account);

        await ProcessAsync(account.Factory);

        await AssertDiscardedAsync(account, attempts: 1, resetEmails: 0);
        await AssertPasswordAsync(account, ChangedPassword);

        // Só o pedido antigo perde a validade.
        await account.Session.ForgotPasswordAsync(account.Email);
        await ProcessAsync(account.Factory);
        Assert.Equal(HttpStatusCode.NoContent, await ResetAsync(account, account.LastToken, "Quarta@Senha4"));
    }

    [Fact]
    public async Task SmtpAceitaMasOEnviadoNaoEhGravado_DepoisDaTrocaNaoSaiOutroToken()
    {
        var faults = new SaveFaults();
        var account = await RequestResetAsync(services =>
            services.ConfigureDbContext<AppDbContext>(options => options.AddInterceptors(faults)));
        faults.FailSent = EmailOutboxProcessor.SaveResultAttempts;
        await ProcessAsync(account.Factory);
        Assert.Equal((EmailOutboxStatus.Processing, 1, null), await StateAsync(account.MessageId));

        // O dono usa o token que recebeu; depois, o prazo da reserva acaba e a mensagem volta.
        var token = account.LastToken;
        Assert.Equal(HttpStatusCode.NoContent, await ResetAsync(account, token, ChangedPassword));
        _clock.Now += TimeSpan.FromSeconds(301);
        await ProcessAsync(account.Factory);

        await AssertDiscardedAsync(account, attempts: 2, resetEmails: 1);
        Assert.Equal(HttpStatusCode.BadRequest, await ResetAsync(account, token, AttackerPassword));
        await AssertPasswordAsync(account, ChangedPassword);
    }

    [Fact]
    public async Task EmailEntregueMasContadoComoFalha_TokenUsado_NovaTentativaNaoGeraOutro()
    {
        var account = await RequestResetAsync();
        var delivered = new List<EmailMessage>();
        account.Factory.Emails.FailWith = message =>
        {
            if (message.Purpose != AuthEmails.PasswordResetPurpose || message.To != account.Email)
            {
                return null;
            }

            delivered.Add(message); // chegou ao dono, mas a resposta do servidor se perdeu
            return new TimeoutException();
        };
        await ProcessAsync(account.Factory);
        Assert.Equal((EmailOutboxStatus.Pending, 1, "TimeoutException"), await StateAsync(account.MessageId));

        Assert.Equal(HttpStatusCode.NoContent, await ResetAsync(account, TokenOf(delivered.Single()), ChangedPassword));
        _clock.Now += TimeSpan.FromSeconds(31);
        await ProcessAsync(account.Factory);

        Assert.Single(delivered);
        await AssertDiscardedAsync(account, attempts: 2, resetEmails: 0);
        await AssertPasswordAsync(account, ChangedPassword);
    }

    [Fact]
    public async Task ReenvioSemAlteracaoDaConta_GeraTokenQueFunciona()
    {
        // A proteção não pode impedir a nova tentativa legítima.
        var account = await RequestResetAsync();
        account.Factory.Emails.FailWith = _ => new TimeoutException();
        await ProcessAsync(account.Factory);
        account.Factory.Emails.FailWith = null;
        _clock.Now += TimeSpan.FromSeconds(31);

        await ProcessAsync(account.Factory);

        Assert.Equal((EmailOutboxStatus.Sent, 2, null), await StateAsync(account.MessageId));
        Assert.Equal(HttpStatusCode.NoContent, await ResetAsync(account, account.LastToken, ChangedPassword));
    }

    [Fact]
    public async Task SecurityStampTrocadoSemTrocarASenha_MensagemEhDescartada()
    {
        var account = await RequestResetAsync();
        using (var scope = account.Factory.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<AppUserManager>();
            Assert.True((await users.UpdateSecurityStampAsync((await users.FindByEmailAsync(account.Email))!)).Succeeded);
        }

        await ProcessAsync(account.Factory);

        await AssertDiscardedAsync(account, attempts: 1, resetEmails: 0);
    }

    [Fact]
    public async Task ErroDeSenhaNaConta_NaoInvalidaOPedido()
    {
        // O bloqueio muda o registro, mas não o SecurityStamp: quem está bloqueado ainda precisa receber o e-mail.
        var account = await RequestResetAsync();
        for (var i = 0; i < 5; i++)
        {
            await account.Session.LoginAsync(account.Email, "Errada@Senha9");
        }

        await ProcessAsync(account.Factory);

        Assert.Equal(HttpStatusCode.NoContent, await ResetAsync(account, account.LastToken, ChangedPassword));
    }

    [Fact]
    public async Task MensagemSemVersaoRegistrada_EhDescartada()
    {
        var account = await RequestResetAsync();
        Guid legacyId;
        await using (var context = database.CreateContext(null))
        {
            var userId = (await context.EmailOutbox.SingleAsync(m => m.Id == account.MessageId)).UserId;
            var legacy = EmailOutboxMessage.Create(userId, account.Email, AuthEmails.PasswordResetPurpose, _clock.Now, TimeSpan.FromMinutes(30));
            context.Add(legacy);
            await context.SaveChangesAsync();
            legacyId = legacy.Id;
        }

        await ProcessAsync(account.Factory);

        Assert.Equal((EmailOutboxStatus.Failed, 1, EmailOutboxProcessor.NotApplicableError), await StateAsync(legacyId));
        Assert.Single(account.Factory.Emails.For(account.Email, AuthEmails.PasswordResetPurpose));
    }

    [Fact]
    public async Task SecurityStamp_NaoEhCopiadoParaAOutboxNemParaOLog()
    {
        var account = await RequestResetAsync();
        await ProcessAsync(account.Factory);

        await using var context = database.CreateContext(null);
        var version = (await context.EmailOutbox.SingleAsync(m => m.Id == account.MessageId)).SecurityVersion!;
        var stamp = (await context.Users.SingleAsync(u => u.Email == account.Email)).SecurityStamp!;
        Assert.Matches("^[0-9A-F]{64}$", version);
        Assert.DoesNotContain(stamp, version, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(account.Factory.Logs.RenderAll(), l =>
            l.Contains(stamp, StringComparison.OrdinalIgnoreCase) || l.Contains(version, StringComparison.OrdinalIgnoreCase)
            || l.Contains(account.LastToken, StringComparison.Ordinal));
    }

    // ---------- Concorrência ----------

    [Fact]
    public async Task SenhaTrocadaEntreAConferenciaEOToken_TokenSaiInvalido()
    {
        // O pior momento possível: a conta já foi conferida e o token está para ser gerado.
        var race = new Race();
        var account = await RequestResetAsync(services =>
        {
            services.AddSingleton(race);
            services.AddTransient<RacingResetTokenProvider>();
            services.Configure<IdentityOptions>(options =>
                options.Tokens.ProviderMap[options.Tokens.PasswordResetTokenProvider] = new TokenProviderDescriptor(typeof(RacingResetTokenProvider)));
        });
        race.BeforeGenerate = user => user.Email == account.Email ? ChangePasswordAsync(account) : Task.CompletedTask;

        await ProcessAsync(account.Factory);

        Assert.True(race.Happened);
        await AssertTokenIsUselessAsync(account, account.LastToken);
    }

    [Fact]
    public async Task SenhaTrocadaDuranteOEnvio_TokenEntregueNaoFunciona()
    {
        var account = await RequestResetAsync();
        account.Factory.Emails.FailWith = message =>
        {
            if (message.To == account.Email && message.Purpose == AuthEmails.PasswordResetPurpose)
            {
                ChangePasswordAsync(account).GetAwaiter().GetResult();
            }

            return null;
        };

        await ProcessAsync(account.Factory);

        await AssertTokenIsUselessAsync(account, account.LastToken);
    }

    [Fact]
    public async Task ProcessamentoETrocaEmParalelo_NuncaSobraTokenValido()
    {
        for (var i = 0; i < 8; i++)
        {
            var account = await RequestResetAsync();

            await Task.WhenAll(
                Task.Run(() => ProcessAsync(account.Factory)),
                Task.Run(() => ProcessAsync(account.Factory)),
                Task.Run(() => ChangePasswordAsync(account)));

            // Conforme a ordem, o e-mail saiu ou foi descartado; em nenhum caso sobra um token que troque a senha.
            var emails = account.Factory.Emails.For(account.Email, AuthEmails.PasswordResetPurpose);
            Assert.InRange(emails.Count, 0, 1);
            foreach (var email in emails)
            {
                await AssertTokenIsUselessAsync(account, TokenOf(email));
            }

            await AssertPasswordAsync(account, ChangedPassword);
        }
    }

    // ---------- Apoio ----------

    private sealed record Account(AuthApiFactory Factory, ApiSession Session, string Email, Guid MessageId)
    {
        public string LastToken => Factory.Emails.LastResetToken(Email);
    }

    /// <summary>Conta confirmada com um pedido de recuperação ainda pendente na Outbox.</summary>
    private async Task<Account> RequestResetAsync(Action<IServiceCollection>? configureServices = null)
    {
        var factory = CreateFactory(configureServices);
        var session = Track(factory.CreateSession());
        factory.DeliverAfterRequests = true;
        var email = await session.RegisterConfirmedAsync();
        factory.DeliverAfterRequests = false;
        using var response = await session.ForgotPasswordAsync(email);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);

        await using var context = database.CreateContext(null);
        var message = await context.EmailOutbox.SingleAsync(m => m.Recipient == email && m.Purpose == AuthEmails.PasswordResetPurpose);
        return new Account(factory, session, email, message.Id);
    }

    private AuthApiFactory CreateFactory(Action<IServiceCollection>? configureServices = null)
    {
        var factory = Track(new AuthApiFactory(database.ConnectionString, configureServices: configureServices));
        factory.DeliverAfterRequests = false;
        return factory;
    }

    private T Track<T>(T disposable) where T : IDisposable
    {
        _disposables.Add(disposable);
        return disposable;
    }

    private async Task ProcessAsync(AuthApiFactory factory)
    {
        var processor = new EmailOutboxProcessor(
            factory.Services.GetRequiredService<IServiceScopeFactory>(), _clock, Options.Create(new EmailOutboxOptions()),
            factory.Services.GetRequiredService<ILogger<EmailOutboxProcessor>>());
        while (await processor.ProcessBatchAsync(CancellationToken.None) > 0)
        {
        }
    }

    /// <summary>A troca de senha de quem está logado, com o mesmo método que a API usa.</summary>
    private static async Task ChangePasswordAsync(Account account)
    {
        using var scope = account.Factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<AppUserManager>();
        var user = (await users.FindByEmailAsync(account.Email))!;
        Assert.True((await users.ChangePasswordIfNotLockedOutAsync(user, ApiSession.StrongPassword, ChangedPassword)).Succeeded);
    }

    private static async Task<HttpStatusCode> ResetAsync(Account account, string token, string newPassword)
    {
        using var response = await account.Session.ResetPasswordAsync(account.Email, token, newPassword);
        return response.StatusCode;
    }

    private static string TokenOf(EmailMessage message) =>
        message.TextBody.Split('\n').Single(line => line.Length > 100 && !line.Contains(' '));

    private async Task AssertDiscardedAsync(Account account, int attempts, int resetEmails)
    {
        Assert.Equal((EmailOutboxStatus.Failed, attempts, EmailOutboxProcessor.NotApplicableError), await StateAsync(account.MessageId));
        Assert.Equal(resetEmails, account.Factory.Emails.For(account.Email, AuthEmails.PasswordResetPurpose).Count);
    }

    private static async Task AssertTokenIsUselessAsync(Account account, string token)
    {
        Assert.Equal(HttpStatusCode.BadRequest, await ResetAsync(account, token, AttackerPassword));
        await AssertPasswordAsync(account, ChangedPassword);
    }

    private static async Task AssertPasswordAsync(Account account, string password)
    {
        using var scope = account.Factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<AppUserManager>();
        Assert.True(await users.CheckPasswordAsync((await users.FindByEmailAsync(account.Email))!, password));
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

    /// <summary>O provedor de verdade, com uma pausa logo antes de o token ser gerado.</summary>
    private sealed class RacingResetTokenProvider(
        IDataProtectionProvider dataProtection,
        IOptions<DataProtectionTokenProviderOptions> options,
        ILogger<DataProtectorTokenProvider<AppUser>> logger,
        Race race) : DataProtectorTokenProvider<AppUser>(dataProtection, options, logger)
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
