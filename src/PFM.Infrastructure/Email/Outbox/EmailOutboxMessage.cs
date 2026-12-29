using PFM.Infrastructure.Identity;

namespace PFM.Infrastructure.Email.Outbox;

/// <summary>Situação de uma mensagem da Outbox. <see cref="Sent"/> e <see cref="Failed"/> são finais.</summary>
internal enum EmailOutboxStatus
{
    /// <summary>Esperando o envio (ou a próxima tentativa).</summary>
    Pending,

    /// <summary>Um worker está enviando. Se ele cair, a mensagem volta a valer em <see cref="EmailOutboxMessage.NextAttemptAt"/>.</summary>
    Processing,

    /// <summary>O servidor SMTP aceitou a mensagem.</summary>
    Sent,

    /// <summary>Falha definitiva: recusada pelo servidor, vencida ou sem mais tentativas.</summary>
    Failed,
}

/// <summary>
/// E-mail a enviar, gravado no banco junto com a operação que o originou. Guarda só QUEM recebe e QUAL e-mail é:
/// códigos e tokens nunca são gravados, porque são gerados na hora do envio (<see cref="EmailOutboxRenderer"/>).
/// </summary>
internal sealed class EmailOutboxMessage
{
    public const int RecipientMaxLength = 256;
    public const int PurposeMaxLength = 50;
    public const int LastErrorMaxLength = 200;

    private EmailOutboxMessage()
    {
    }

    public Guid Id { get; private set; }

    public Guid UserId { get; private set; }

    public string Recipient { get; private set; } = string.Empty;

    /// <summary>Tipo do e-mail (define o template), ex.: "login-code".</summary>
    public string Purpose { get; private set; } = string.Empty;

    public EmailOutboxStatus Status { get; private set; }

    /// <summary>Envios já iniciados. Conta no início, para uma queda no meio do envio também gastar uma tentativa.</summary>
    public int Attempts { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>
    /// Estado de segurança da conta no pedido (<see cref="AccountSecurityVersion"/>). Só na recuperação de senha e no código de login: se a conta
    /// mudou desde então, a mensagem é descartada em vez de gerar uma credencial nova.
    /// </summary>
    public string? SecurityVersion { get; private set; }

    /// <summary>
    /// Quando a mensagem pode ser pega. Em <see cref="EmailOutboxStatus.Processing"/>, é o fim do prazo do worker
    /// que a pegou: depois disso, outro pode assumir.
    /// </summary>
    public DateTimeOffset NextAttemptAt { get; private set; }

    /// <summary>Depois disso o e-mail não serve mais (ex.: código de um login que já expirou). Nulo: não vence.</summary>
    public DateTimeOffset? ExpiresAt { get; private set; }

    /// <summary>Quando chegou a um estado final.</summary>
    public DateTimeOffset? ProcessedAt { get; private set; }

    /// <summary>Tipo do último erro, sem o texto do servidor (que pode trazer o endereço).</summary>
    public string? LastError { get; private set; }

    public static EmailOutboxMessage Create(
        Guid userId, string recipient, string purpose, DateTimeOffset now, TimeSpan? validity, string? securityVersion = null) => new()
    {
        Id = Guid.NewGuid(),
        UserId = userId,
        Recipient = recipient,
        Purpose = purpose,
        Status = EmailOutboxStatus.Pending,
        CreatedAt = now,
        NextAttemptAt = now,
        ExpiresAt = now + validity,
        SecurityVersion = securityVersion,
    };

    public bool IsDue(DateTimeOffset now) =>
        Status is (EmailOutboxStatus.Pending or EmailOutboxStatus.Processing) && NextAttemptAt <= now;

    public bool IsExpiredAt(DateTimeOffset instant) => ExpiresAt <= instant;

    /// <summary>Reserva a mensagem para um worker por <paramref name="lease"/>.</summary>
    public void Claim(DateTimeOffset now, TimeSpan lease)
    {
        Status = EmailOutboxStatus.Processing;
        Attempts++;
        NextAttemptAt = now + lease;
    }

    public void MarkSent(DateTimeOffset now)
    {
        Status = EmailOutboxStatus.Sent;
        ProcessedAt = now;
        LastError = null;
    }

    public void ScheduleRetry(DateTimeOffset nextAttemptAt, string error)
    {
        Status = EmailOutboxStatus.Pending;
        NextAttemptAt = nextAttemptAt;
        LastError = Truncate(error);
    }

    public void MarkFailed(DateTimeOffset now, string error)
    {
        Status = EmailOutboxStatus.Failed;
        ProcessedAt = now;
        LastError = Truncate(error);
    }

    private static string Truncate(string error) => error.Length <= LastErrorMaxLength ? error : error[..LastErrorMaxLength];
}
