using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PFM.Application.Common.Email;
using PFM.Infrastructure.Persistence;

namespace PFM.Infrastructure.Email.Outbox;

/// <summary>
/// Envia as mensagens da Outbox. Cada uma é reservada antes do envio (<see cref="EmailOutboxMessage.Claim"/>), num UPDATE
/// conferido pelo <c>rowversion</c>: se dois workers tentarem a mesma, o banco só aceita o primeiro, e o outro a pula.
/// <para>
/// Entrega "pelo menos uma vez": se o servidor SMTP aceitar o e-mail e o banco não conseguir gravar isso, a mensagem é
/// enviada de novo quando o prazo da reserva acaba. SMTP não tem como evitar isso; o Message-ID fixo ajuda o
/// provedor a descartar a cópia.
/// </para>
/// </summary>
internal sealed class EmailOutboxProcessor(
    IServiceScopeFactory scopeFactory,
    TimeProvider timeProvider,
    IOptions<EmailOutboxOptions> options,
    ILogger<EmailOutboxProcessor> logger)
{
    public const string ExpiredError = "Expired";
    public const string AttemptsExhaustedError = "AttemptsExhausted";
    public const string NotApplicableError = "NotApplicable";

    /// <summary>Tentativas de gravar o resultado de um envio que já aconteceu.</summary>
    internal const int SaveResultAttempts = 3;

    private const int CleanUpBatchSize = 100;

    /// <summary>Processa um lote. Devolve quantas mensagens estavam na vez (lote cheio: pode haver mais).</summary>
    public async Task<int> ProcessBatchAsync(CancellationToken cancellationToken)
    {
        var ids = await GetDueIdsAsync(cancellationToken);
        foreach (var id in ids)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await ProcessAsync(id, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                // Uma mensagem com problema não impede as outras; ela volta quando o prazo da reserva acabar.
                logger.LogError("Falha ao processar a mensagem {MessageId} da Outbox: {Error}.", id, EmailErrors.Describe(ex));
            }
        }

        return ids.Count;
    }

    /// <summary>Apaga as mensagens finalizadas há mais tempo que a retenção. Pendentes nunca são apagadas.</summary>
    public async Task<int> CleanUpAsync(CancellationToken cancellationToken)
    {
        var limit = timeProvider.GetUtcNow() - options.Value.Retention;
        var removed = 0;
        while (true)
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var finished = await dbContext.EmailOutbox
                .Where(m => (m.Status == EmailOutboxStatus.Sent || m.Status == EmailOutboxStatus.Failed) && m.ProcessedAt < limit)
                .OrderBy(m => m.ProcessedAt)
                .Take(CleanUpBatchSize)
                .ToListAsync(cancellationToken);

            dbContext.EmailOutbox.RemoveRange(finished);
            await dbContext.SaveChangesAsync(cancellationToken);
            removed += finished.Count;
            if (finished.Count < CleanUpBatchSize)
            {
                return removed;
            }
        }
    }

    private async Task<List<Guid>> GetDueIdsAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = timeProvider.GetUtcNow();

        // Inclui as que ficaram em Processing com o prazo vencido (o processo caiu no meio do envio).
        return await dbContext.EmailOutbox
            .Where(m => (m.Status == EmailOutboxStatus.Pending || m.Status == EmailOutboxStatus.Processing) && m.NextAttemptAt <= now)
            .OrderBy(m => m.NextAttemptAt)
            .Take(options.Value.BatchSize)
            .Select(m => m.Id)
            .ToListAsync(cancellationToken);
    }

    private async Task ProcessAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var message = await dbContext.EmailOutbox.FirstOrDefaultAsync(m => m.Id == id, cancellationToken);
        if (message is null || !await TryClaimAsync(dbContext, message, cancellationToken))
        {
            return;
        }

        string? error = null;
        var permanent = false;
        try
        {
            var email = await scope.ServiceProvider.GetRequiredService<EmailOutboxRenderer>().RenderAsync(message);
            if (email is null)
            {
                (error, permanent) = (NotApplicableError, true);
            }
            else
            {
                // Não usa o token de parada da aplicação: interromper no meio deixaria a dúvida se o e-mail saiu.
                using var timeout = new CancellationTokenSource(options.Value.SendTimeout);
                await scope.ServiceProvider.GetRequiredService<IEmailSender>().SendAsync(email, timeout.Token);
            }
        }
        catch (Exception ex)
        {
            (error, permanent) = (EmailErrors.Describe(ex), ex is EmailRejectedException);
        }

        ApplyResult(message, error, permanent);
        await SaveResultAsync(dbContext, message);
    }

    /// <summary>Reserva a mensagem. <c>false</c>: outro worker a pegou antes, ou ela não deve mais ser enviada.</summary>
    private async Task<bool> TryClaimAsync(AppDbContext dbContext, EmailOutboxMessage message, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        if (!message.IsDue(now))
        {
            return false;
        }

        if (message.IsExpiredAt(now))
        {
            message.MarkFailed(now, ExpiredError);
        }
        else if (message.Attempts >= options.Value.MaxAttempts)
        {
            // Só chega aqui a que caiu no meio da última tentativa.
            message.MarkFailed(now, AttemptsExhaustedError);
        }
        else
        {
            message.Claim(now, options.Value.Lease);
        }

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return false;
        }

        if (message.Status == EmailOutboxStatus.Failed)
        {
            LogFailed(message);
            return false;
        }

        return true;
    }

    private void ApplyResult(EmailOutboxMessage message, string? error, bool permanent)
    {
        var now = timeProvider.GetUtcNow();
        if (error is null)
        {
            message.MarkSent(now);
            return;
        }

        var nextAttemptAt = now + options.Value.RetryDelay(message.Attempts);
        if (permanent || message.Attempts >= options.Value.MaxAttempts || message.IsExpiredAt(nextAttemptAt))
        {
            message.MarkFailed(now, error);
        }
        else
        {
            message.ScheduleRetry(nextAttemptAt, error);
        }
    }

    /// <summary>
    /// Grava o resultado, insistindo um pouco: depois que o SMTP aceitou o e-mail, perder esta gravação significa
    /// enviá-lo de novo. Não é cancelado pela parada da aplicação, pelo mesmo motivo.
    /// </summary>
    private async Task SaveResultAsync(AppDbContext dbContext, EmailOutboxMessage message)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await dbContext.SaveChangesAsync(CancellationToken.None);
                break;
            }
            catch (DbUpdateConcurrencyException)
            {
                logger.LogWarning("Mensagem {MessageId} da Outbox: outro worker a assumiu antes de o resultado ser gravado.", message.Id);
                return;
            }
            catch (Exception ex) when (attempt < SaveResultAttempts)
            {
                logger.LogWarning("Mensagem {MessageId} da Outbox: resultado não gravado ({Error}); tentando de novo.",
                    message.Id, EmailErrors.Describe(ex));
                await Task.Delay(TimeSpan.FromMilliseconds(500 * attempt), CancellationToken.None);
            }
            catch (Exception ex)
            {
                logger.LogError("Mensagem {MessageId} da Outbox: resultado '{Status}' não gravado ({Error}); ela será processada de novo.",
                    message.Id, message.Status, EmailErrors.Describe(ex));
                return;
            }
        }

        switch (message.Status)
        {
            case EmailOutboxStatus.Sent:
                logger.LogInformation("E-mail '{Purpose}' enviado ao usuário {UserId} (mensagem {MessageId}, tentativa {Attempt}).",
                    message.Purpose, message.UserId, message.Id, message.Attempts);
                break;
            case EmailOutboxStatus.Failed:
                LogFailed(message);
                break;
            default:
                logger.LogWarning("E-mail '{Purpose}' ao usuário {UserId} não enviado na tentativa {Attempt} ({Error}); nova tentativa em {NextAttemptAt:O}.",
                    message.Purpose, message.UserId, message.Attempts, message.LastError, message.NextAttemptAt);
                break;
        }
    }

    private void LogFailed(EmailOutboxMessage message) =>
        logger.LogError("Falha definitiva no e-mail '{Purpose}' ao usuário {UserId} (mensagem {MessageId}) depois de {Attempts} tentativa(s): {Error}.",
            message.Purpose, message.UserId, message.Id, message.Attempts, message.LastError);
}
