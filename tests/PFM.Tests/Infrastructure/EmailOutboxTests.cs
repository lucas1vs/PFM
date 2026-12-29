using System.Net;
using MailKit.Net.Smtp;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MimeKit;
using PFM.Infrastructure.Email;
using PFM.Infrastructure.Email.Outbox;
using PFM.Infrastructure.Identity;
using PFM.Infrastructure.Persistence;
using PFM.Tests.Api.Auth;

namespace PFM.Tests.Infrastructure;

/// <summary>
/// Outbox de e-mails com SQL Server real (Testcontainers): gravação atômica, envio, novas tentativas, recuperação,
/// concorrência e retenção. A validade dos pedidos de recuperação de senha está em <see cref="PasswordResetOutboxTests"/>. O banco é compartilhado, então cada teste confere só as mensagens do próprio usuário.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class EmailOutboxTests(SqlServerFixture database) : IDisposable
{
    private readonly List<IDisposable> _disposables = [];
    private readonly ManualClock _clock = new();

    public void Dispose()
    {
        foreach (var disposable in Enumerable.Reverse(_disposables))
        {
            disposable.Dispose();
        }
    }

    // ---------- Gravação ----------

    [Fact]
    public async Task Cadastro_GravaAMensagem_SemOCodigo_EODepoisEnvia()
    {
        var factory = CreateFactory();
        var (email, userId) = await RegisterAsync(factory);

        var message = await SingleAsync(userId);
        Assert.Equal((EmailOutboxStatus.Pending, 0, AuthEmails.ConfirmationPurpose, email),
            (message.Status, message.Attempts, message.Purpose, message.Recipient));
        Assert.Empty(factory.Emails.For(email));

        await factory.DeliverEmailsAsync();

        var code = factory.Emails.LastCode(email, CapturingEmailSender.ConfirmationPurpose);
        Assert.Matches(@"^\d{6}$", code);
        message = await SingleAsync(userId);
        Assert.Equal((EmailOutboxStatus.Sent, 1), (message.Status, message.Attempts));
        Assert.NotNull(message.ProcessedAt);
        Assert.DoesNotContain(code, await RowTextAsync(userId, "Recipient", "Purpose", "Status", "LastError"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ColunasDaOutbox_NaoTemOndeGuardarCodigoNemToken()
    {
        await using var context = database.CreateContext(null);

        var columns = context.Model.FindEntityType(typeof(EmailOutboxMessage))!.GetProperties().Select(p => p.Name).Order(StringComparer.Ordinal);

        // Uma coluna nova precisa ser avaliada: segredo não pode ficar em repouso.
        Assert.Equal(["Attempts", "CreatedAt", "ExpiresAt", "Id", "LastError", "NextAttemptAt", "ProcessedAt", "Purpose", "Recipient", "SecurityVersion", "Status", "UserId", "Version"], columns);
    }

    [Fact]
    public async Task UsuarioEMensagem_SaoGravadosJuntosOuNenhumDosDois()
    {
        var factory = CreateFactory();
        using var scope = factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<AppUserManager>();
        var email = ApiSession.NewEmail();
        var user = new AppUser { Id = Guid.NewGuid(), UserName = email, Email = email, DisplayName = "Maria" };

        // A mensagem é inválida (tipo maior que a coluna): o banco recusa, e a conta não pode ficar criada sem ela.
        scope.ServiceProvider.GetRequiredService<EmailOutbox>().Add(user, new string('x', EmailOutboxMessage.PurposeMaxLength + 1));
        await Assert.ThrowsAsync<DbUpdateException>(() => users.CreateAsync(user, ApiSession.StrongPassword));

        await using var context = database.CreateContext(null);
        Assert.False(await context.Users.AnyAsync(u => u.Id == user.Id));
        Assert.False(await context.EmailOutbox.AnyAsync(m => m.UserId == user.Id));
    }

    [Fact]
    public async Task CadastroRecusado_NaoDeixaMensagem()
    {
        var factory = CreateFactory();
        var (email, userId) = await RegisterAsync(factory);
        using var session = factory.CreateSession();
        await session.RefreshCsrfAsync();

        // Repetido: só a mensagem para o dono da conta existente, nada da conta que não foi criada.
        await session.RegisterAsync("Outra Pessoa", email, ApiSession.StrongPassword);

        await using var context = database.CreateContext(null);
        Assert.Equal(2, await context.EmailOutbox.CountAsync(m => m.Recipient == email && m.UserId == userId));
        Assert.Equal(2, await context.EmailOutbox.CountAsync(m => m.Recipient == email));
    }

    [Fact]
    public async Task UsuarioApagado_LevaAsMensagensJunto()
    {
        var factory = CreateFactory();
        var (_, userId) = await RegisterAsync(factory);
        await using var context = database.CreateContext(null);

        context.Users.Remove(await context.Users.SingleAsync(u => u.Id == userId));
        await context.SaveChangesAsync();

        Assert.False(await context.EmailOutbox.AnyAsync(m => m.UserId == userId));
    }

    // ---------- Falhas e novas tentativas ----------

    [Fact]
    public async Task SmtpForaDoAr_ApiRespondeNormalmente_EOEmailSaiDepois()
    {
        var factory = CreateFactory();
        factory.Emails.FailWith = _ => new System.Net.Sockets.SocketException();
        var (email, userId) = await RegisterAsync(factory); // RegisterAsync confere o 202

        await ProcessAsync(factory);
        var message = await SingleAsync(userId);
        Assert.Equal((EmailOutboxStatus.Pending, 1, "SocketException"), (message.Status, message.Attempts, message.LastError));
        Assert.Equal(_clock.Now.AddSeconds(30), message.NextAttemptAt, TimeSpan.FromSeconds(1));

        factory.Emails.FailWith = null;
        await ProcessAsync(factory); // ainda não é a hora
        Assert.Empty(factory.Emails.For(email));
        _clock.Now += TimeSpan.FromSeconds(31);
        await ProcessAsync(factory);

        Assert.Single(factory.Emails.For(email));
        Assert.Equal((EmailOutboxStatus.Sent, 2, null), await StateAsync(userId));
    }

    [Fact]
    public async Task FalhaTransitoria_EsperaODobroACadaVez_EDesisteNoLimite()
    {
        var factory = CreateFactory();
        factory.Emails.FailWith = _ => new TimeoutException();
        var (_, userId) = await RegisterAsync(factory);
        var options = new EmailOutboxOptions { MaxAttempts = 4, RetryBaseSeconds = 30, RetryMaxSeconds = 100 };

        var delays = new List<double>();
        while ((await SingleAsync(userId)).Status == EmailOutboxStatus.Pending)
        {
            await ProcessAsync(factory, options);
            var message = await SingleAsync(userId);
            if (message.Status == EmailOutboxStatus.Pending)
            {
                delays.Add(Math.Round((message.NextAttemptAt - _clock.Now).TotalSeconds));
                _clock.Now = message.NextAttemptAt;
            }
        }

        Assert.Equal([30, 60, 100], delays); // o máximo configurado corta o 120
        Assert.Equal((EmailOutboxStatus.Failed, 4, "TimeoutException"), await StateAsync(userId));

        // Final é final: mais nada é enviado.
        factory.Emails.FailWith = null;
        _clock.Now += TimeSpan.FromDays(1);
        await ProcessAsync(factory, options);
        Assert.Equal((EmailOutboxStatus.Failed, 4, "TimeoutException"), await StateAsync(userId));
    }

    [Fact]
    public async Task RecusaDefinitivaDoServidor_FalhaNaPrimeiraTentativa_SemOTextoDoServidor()
    {
        var factory = CreateFactory();
        factory.Emails.FailWith = m => new EmailRejectedException(EmailErrors.Describe(new SmtpCommandException(
            SmtpErrorCode.RecipientNotAccepted, SmtpStatusCode.MailboxUnavailable, new MailboxAddress("", m.To), $"550 {m.To} não existe")));
        var (email, userId) = await RegisterAsync(factory);

        await ProcessAsync(factory);

        Assert.Equal((EmailOutboxStatus.Failed, 1, "SmtpCommandException 550 RecipientNotAccepted"), await StateAsync(userId));
        Assert.DoesNotContain(factory.Logs.RenderAll(), l => l.Contains(email, StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(SmtpErrorCode.RecipientNotAccepted, SmtpStatusCode.MailboxUnavailable, true)]
    [InlineData(SmtpErrorCode.MessageNotAccepted, SmtpStatusCode.TransactionFailed, true)]
    [InlineData(SmtpErrorCode.RecipientNotAccepted, SmtpStatusCode.MailboxBusy, false)] // 450: tente depois
    [InlineData(SmtpErrorCode.SenderNotAccepted, SmtpStatusCode.MailboxUnavailable, false)] // configuração do remetente
    public void ErroDoSmtp_DefinitivoOuTransitorio(SmtpErrorCode code, SmtpStatusCode status, bool permanent)
    {
        Assert.Equal(permanent, EmailErrors.IsPermanent(new SmtpCommandException(code, status, "texto do servidor")));
    }

    [Fact]
    public async Task CodigoDeLoginAtrasado_VenceEmVezDeSairForaDeHora()
    {
        var factory = CreateFactory();
        using var session = factory.CreateSession();
        factory.DeliverAfterRequests = true;
        var email = await session.RegisterConfirmedAsync();
        factory.DeliverAfterRequests = false;
        await session.LoginAsync(email, ApiSession.StrongPassword);

        _clock.Now += TimeSpan.FromMinutes(6);
        await ProcessAsync(factory);

        Assert.Empty(factory.Emails.For(email, CapturingEmailSender.LoginCodePurpose));
        await using var context = database.CreateContext(null);
        var message = await context.EmailOutbox.SingleAsync(m => m.Recipient == email && m.Purpose == AuthEmails.LoginCodePurpose);
        Assert.Equal((EmailOutboxStatus.Failed, EmailOutboxProcessor.ExpiredError), (message.Status, message.LastError));
    }

    // ---------- Reinício e concorrência ----------

    [Fact]
    public async Task ReinicioDaApi_NaoPerdeAMensagemPendente()
    {
        string email;
        using (var before = new AuthApiFactory(database.ConnectionString) { DeliverAfterRequests = false })
        {
            (email, _) = await RegisterAsync(before);
        }

        var after = CreateFactory();
        await after.DeliverEmailsAsync();

        // O código gerado depois do reinício funciona.
        using var session = after.CreateSession();
        await session.RefreshCsrfAsync();
        var confirm = await session.ConfirmEmailAsync(email, after.Emails.LastCode(email, CapturingEmailSender.ConfirmationPurpose));
        Assert.Equal(HttpStatusCode.NoContent, confirm.StatusCode);
    }

    [Fact]
    public async Task MensagemPresaEmProcessamento_VoltaDepoisDoPrazo()
    {
        var factory = CreateFactory();
        var (email, userId) = await RegisterAsync(factory);
        await ClaimAndCrashAsync(userId);

        await ProcessAsync(factory);
        Assert.Equal((EmailOutboxStatus.Processing, 1, null), await StateAsync(userId)); // ainda no prazo do outro worker

        _clock.Now += TimeSpan.FromSeconds(301);
        await ProcessAsync(factory);
        Assert.Equal((EmailOutboxStatus.Sent, 2, null), await StateAsync(userId));
        Assert.Single(factory.Emails.For(email));
    }

    [Fact]
    public async Task QuedaNaUltimaTentativa_NaoFicaPresaParaSempre()
    {
        var factory = CreateFactory();
        var (email, userId) = await RegisterAsync(factory);
        await ClaimAndCrashAsync(userId);
        _clock.Now += TimeSpan.FromSeconds(301);

        await ProcessAsync(factory, new EmailOutboxOptions { MaxAttempts = 1 });

        Assert.Equal((EmailOutboxStatus.Failed, 1, EmailOutboxProcessor.AttemptsExhaustedError), await StateAsync(userId));
        Assert.Empty(factory.Emails.For(email));
    }

    [Fact]
    public async Task VariosWorkersAoMesmoTempo_EnviamCadaMensagemUmaVez()
    {
        var factory = CreateFactory();
        factory.Emails.SendDelay = TimeSpan.FromMilliseconds(20);
        var (email, userId) = await RegisterAsync(factory);
        await using (var context = database.CreateContext(null))
        {
            var user = await context.Users.SingleAsync(u => u.Id == userId);
            context.EmailOutbox.AddRange(Enumerable.Range(0, 19).Select(_ =>
                EmailOutboxMessage.Create(user.Id, user.Email!, AuthEmails.RegistrationAttemptPurpose, _clock.Now, null)));
            await context.SaveChangesAsync();
        }

        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => ProcessAsync(factory))));

        var sent = factory.Emails.For(email);
        Assert.Equal(20, sent.Count);
        Assert.Equal(20, sent.Select(m => m.MessageId).Distinct().Count());
        await using var check = database.CreateContext(null);
        Assert.All(await check.EmailOutbox.Where(m => m.UserId == userId).ToListAsync(),
            m => Assert.Equal((EmailOutboxStatus.Sent, 1), (m.Status, m.Attempts)));
    }

    [Fact]
    public async Task MensagemEnviada_NaoVoltaASerProcessada()
    {
        var factory = CreateFactory();
        var (email, userId) = await RegisterAsync(factory);
        await ProcessAsync(factory);

        _clock.Now += TimeSpan.FromDays(1);
        await ProcessAsync(factory);

        Assert.Single(factory.Emails.For(email));
        Assert.Equal((EmailOutboxStatus.Sent, 1, null), await StateAsync(userId));
    }

    [Fact]
    public async Task BancoCaiDepoisDoSmtpAceitar_InsisteNaGravacaoENaoDuplica()
    {
        var faults = new SaveFaults();
        var factory = CreateFactory(faults);
        var (email, userId) = await RegisterAsync(factory);
        faults.FailSent = EmailOutboxProcessor.SaveResultAttempts - 1;

        await ProcessAsync(factory);

        Assert.Single(factory.Emails.For(email));
        Assert.Equal((EmailOutboxStatus.Sent, 1, null), await StateAsync(userId));
    }

    [Fact]
    public async Task BancoNaoVoltaDepoisDoSmtpAceitar_ReenviaComOMesmoMessageId()
    {
        // A limitação conhecida do SMTP: aqui a entrega é "pelo menos uma vez".
        var faults = new SaveFaults();
        var factory = CreateFactory(faults);
        var (email, userId) = await RegisterAsync(factory);
        faults.FailSent = EmailOutboxProcessor.SaveResultAttempts;

        await ProcessAsync(factory);
        Assert.Equal((EmailOutboxStatus.Processing, 1, null), await StateAsync(userId));
        _clock.Now += TimeSpan.FromSeconds(301);
        await ProcessAsync(factory);

        Assert.Equal((EmailOutboxStatus.Sent, 2, null), await StateAsync(userId));
        var copies = factory.Emails.For(email);
        Assert.Equal(2, copies.Count);
        Assert.Single(copies.Select(m => m.MessageId).Distinct());
    }

    // ---------- Retenção ----------

    [Fact]
    public async Task Limpeza_ApagaSoAsFinalizadasAntigas()
    {
        var factory = CreateFactory();
        var (_, userId) = await RegisterAsync(factory);
        Guid oldSent, oldFailed, recent, pending;
        await using (var context = database.CreateContext(null))
        {
            EmailOutboxMessage Create(TimeSpan age) =>
                EmailOutboxMessage.Create(userId, "x@example.com", AuthEmails.PasswordChangedPurpose, _clock.Now - age, null);

            var messages = new[] { Create(TimeSpan.FromDays(8)), Create(TimeSpan.FromDays(8)), Create(TimeSpan.FromDays(6)), Create(TimeSpan.FromDays(60)) };
            messages[0].MarkSent(_clock.Now.AddDays(-8));
            messages[1].MarkFailed(_clock.Now.AddDays(-8), "TimeoutException");
            messages[2].MarkSent(_clock.Now.AddDays(-6));
            context.EmailOutbox.AddRange(messages);
            await context.SaveChangesAsync();
            (oldSent, oldFailed, recent, pending) = (messages[0].Id, messages[1].Id, messages[2].Id, messages[3].Id);
        }

        Assert.True(await Processor(factory).CleanUpAsync(CancellationToken.None) >= 2);

        await using var check = database.CreateContext(null);
        var remaining = await check.EmailOutbox.Where(m => m.UserId == userId).Select(m => m.Id).ToListAsync();
        Assert.DoesNotContain(oldSent, remaining);
        Assert.DoesNotContain(oldFailed, remaining);
        Assert.Contains(recent, remaining);
        Assert.Contains(pending, remaining);
    }

    // ---------- Worker de verdade ----------

    [Fact]
    public async Task Worker_EnviaSozinho_ESobreviveAUmaFalha()
    {
        var factory = Track(new AuthApiFactory(database.ConnectionString, runEmailWorker: true, settings: new Dictionary<string, string?>
        {
            ["Email:Outbox:RetryBaseSeconds"] = "1",
            ["Email:Outbox:PollingIntervalSeconds"] = "1",
        }));
        var failures = 0;
        factory.Emails.FailWith = _ => Interlocked.Increment(ref failures) == 1 ? new InvalidOperationException("falha inesperada") : null;

        var (email, userId) = await RegisterAsync(factory);

        for (var i = 0; i < 150 && (await SingleAsync(userId)).Status != EmailOutboxStatus.Sent; i++)
        {
            await Task.Delay(100);
        }

        Assert.Equal(EmailOutboxStatus.Sent, (await SingleAsync(userId)).Status);
        Assert.Single(factory.Emails.For(email));
        Assert.True(failures >= 2);
        Assert.DoesNotContain(factory.Logs.RenderAll(), l => l.Contains("falha inesperada", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("BatchSize", "0")]
    [InlineData("MaxAttempts", "0")]
    [InlineData("RetryMaxSeconds", "1")]
    [InlineData("LeaseSeconds", "5")]
    [InlineData("RetentionDays", "0")]
    public void ConfiguracaoInvalida_NaoSobe(string key, string value)
    {
        var ex = Assert.Throws<OptionsValidationException>(() =>
            StartupValidation.Run("Development", new Dictionary<string, string?> { [$"Email:Outbox:{key}"] = value }));

        Assert.Contains("Email:Outbox", ex.Message);
    }

    // ---------- Apoio ----------

    private AuthApiFactory CreateFactory(SaveFaults? faults = null)
    {
        var factory = Track(new AuthApiFactory(database.ConnectionString, configureServices: faults is null ? null : services =>
            services.ConfigureDbContext<AppDbContext>(options => options.AddInterceptors(faults))));
        factory.DeliverAfterRequests = false;
        return factory;
    }

    private T Track<T>(T disposable) where T : IDisposable
    {
        _disposables.Add(disposable);
        return disposable;
    }

    private EmailOutboxProcessor Processor(AuthApiFactory factory, EmailOutboxOptions? options = null) => new(
        factory.Services.GetRequiredService<IServiceScopeFactory>(), _clock, Options.Create(options ?? new EmailOutboxOptions()),
        factory.Services.GetRequiredService<ILogger<EmailOutboxProcessor>>());

    private async Task ProcessAsync(AuthApiFactory factory, EmailOutboxOptions? options = null)
    {
        var processor = Processor(factory, options);
        while (await processor.ProcessBatchAsync(CancellationToken.None) > 0)
        {
        }
    }

    private async Task<(string Email, Guid UserId)> RegisterAsync(AuthApiFactory factory)
    {
        using var session = factory.CreateSession();
        await session.RefreshCsrfAsync();
        var email = ApiSession.NewEmail();
        using var response = await session.RegisterAsync("Maria", email, ApiSession.StrongPassword);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        await using var context = database.CreateContext(null);
        return (email, (await context.Users.SingleAsync(u => u.Email == email)).Id);
    }

    /// <summary>Um worker reservou a mensagem e o processo morreu antes de terminar.</summary>
    private async Task ClaimAndCrashAsync(Guid userId)
    {
        await using var context = database.CreateContext(null);
        (await context.EmailOutbox.SingleAsync(m => m.UserId == userId)).Claim(_clock.Now, TimeSpan.FromSeconds(300));
        await context.SaveChangesAsync();
    }

    private async Task<EmailOutboxMessage> SingleAsync(Guid userId)
    {
        await using var context = database.CreateContext(null);
        return await context.EmailOutbox.SingleAsync(m => m.UserId == userId);
    }

    private async Task<(EmailOutboxStatus, int, string?)> StateAsync(Guid userId)
    {
        var message = await SingleAsync(userId);
        return (message.Status, message.Attempts, message.LastError);
    }

    private async Task<string> RowTextAsync(Guid userId, params string[] columns)
    {
        await using var connection = new SqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT CONCAT_WS('|', {string.Join(", ", columns)}) FROM EmailOutbox WHERE UserId = @id";
        command.Parameters.AddWithValue("@id", userId);
        return (string)(await command.ExecuteScalarAsync())!;
    }
}

/// <summary>Relógio que só anda quando o teste manda. Começa um pouco à frente, para o que a API acabou de gravar já estar na vez.</summary>
internal sealed class ManualClock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow.AddSeconds(20);

    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>Simula o banco fora do ar só na gravação do "enviado".</summary>
internal sealed class SaveFaults : SaveChangesInterceptor
{
    public int FailSent;

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        var marksSent = eventData.Context!.ChangeTracker.Entries<EmailOutboxMessage>().Any(e => e.Entity.Status == EmailOutboxStatus.Sent);
        return marksSent && Interlocked.Decrement(ref FailSent) >= 0
            ? throw new DbUpdateException("banco fora do ar")
            : ValueTask.FromResult(result);
    }
}
