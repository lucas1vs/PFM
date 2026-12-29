namespace PFM.Infrastructure.Email.Outbox;

/// <summary>Processamento da Outbox: seção "Email:Outbox". Os padrões servem para desenvolvimento e produção.</summary>
public sealed class EmailOutboxOptions
{
    public const string SectionName = "Email:Outbox";

    /// <summary>Intervalo entre consultas à fila. Uma mensagem nova acorda o worker na hora; isto cobre as novas tentativas.</summary>
    public int PollingIntervalSeconds { get; set; } = 5;

    /// <summary>Mensagens lidas por vez.</summary>
    public int BatchSize { get; set; } = 10;

    public int MaxAttempts { get; set; } = 8;

    /// <summary>Espera depois da primeira falha; dobra a cada nova falha, até <see cref="RetryMaxSeconds"/>.</summary>
    public int RetryBaseSeconds { get; set; } = 30;

    public int RetryMaxSeconds { get; set; } = 1800;

    /// <summary>
    /// Prazo de um worker com a mensagem. O envio é interrompido na metade dele, para nunca haver dois workers
    /// enviando a mesma mensagem.
    /// </summary>
    public int LeaseSeconds { get; set; } = 300;

    /// <summary>Dias que as mensagens finalizadas (enviadas ou com falha definitiva) ficam no banco.</summary>
    public int RetentionDays { get; set; } = 7;

    internal TimeSpan PollingInterval => TimeSpan.FromSeconds(PollingIntervalSeconds);

    internal TimeSpan Lease => TimeSpan.FromSeconds(LeaseSeconds);

    internal TimeSpan SendTimeout => Lease / 2;

    internal TimeSpan Retention => TimeSpan.FromDays(RetentionDays);

    internal bool IsValid => PollingIntervalSeconds >= 1 && BatchSize is >= 1 and <= 100 && MaxAttempts >= 1
        && RetryBaseSeconds >= 1 && RetryMaxSeconds >= RetryBaseSeconds && LeaseSeconds >= 30 && RetentionDays >= 1;

    /// <summary>Espera depois da falha de número <paramref name="attempts"/>: base, 2x, 4x... até o máximo.</summary>
    internal TimeSpan RetryDelay(int attempts) =>
        TimeSpan.FromSeconds(Math.Min(RetryMaxSeconds, RetryBaseSeconds * Math.Pow(2, attempts - 1)));
}
