using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace PFM.Infrastructure.Email.Outbox;

/// <summary>
/// Processa a Outbox enquanto a API está no ar: na hora em que uma mensagem é gravada e a cada
/// <see cref="EmailOutboxOptions.PollingIntervalSeconds"/>. Nenhum erro encerra o worker.
/// </summary>
internal sealed class EmailOutboxWorker(
    EmailOutboxProcessor processor,
    EmailOutboxSignal signal,
    TimeProvider timeProvider,
    IOptions<EmailOutboxOptions> options,
    ILogger<EmailOutboxWorker> logger) : BackgroundService
{
    private static readonly TimeSpan CleanUpInterval = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var nextCleanUp = timeProvider.GetUtcNow();
        while (!stoppingToken.IsCancellationRequested)
        {
            var found = 0;
            try
            {
                found = await processor.ProcessBatchAsync(stoppingToken);
                if (timeProvider.GetUtcNow() >= nextCleanUp)
                {
                    nextCleanUp = timeProvider.GetUtcNow() + CleanUpInterval;
                    var removed = await processor.CleanUpAsync(stoppingToken);
                    if (removed > 0)
                    {
                        logger.LogInformation("Outbox de e-mails: {Count} mensagens antigas apagadas.", removed);
                    }
                }
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError("Outbox de e-mails indisponível ({Error}); nova tentativa em {Interval}.",
                    EmailErrors.Describe(ex), options.Value.PollingInterval);
            }

            if (found < options.Value.BatchSize)
            {
                await signal.WaitAsync(options.Value.PollingInterval, stoppingToken);
            }
        }
    }
}
