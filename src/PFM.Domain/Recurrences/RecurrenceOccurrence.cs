using PFM.Domain.Common;
using PFM.Domain.Transactions;

namespace PFM.Domain.Recurrences;

/// <summary>
/// Uma data programada de uma recorrência. <see cref="ScheduledDate"/> é a data que a regra programou e nunca
/// muda: é ela que impede (índice único com a recorrência) que a mesma data seja gerada duas vezes, mesmo que o
/// lançamento seja antecipado ou adiado. A situação financeira (previsto, confirmado, cancelado) é a do
/// lançamento ligado; a ocorrência só guarda o que é dela.
/// </summary>
public sealed class RecurrenceOccurrence : Entity, IUserOwned
{
    public Guid UserId { get; private set; }

    Guid? IUserOwned.UserId => UserId;

    public Guid RecurrenceId { get; private set; }

    public DateOnly ScheduledDate { get; private set; }

    /// <summary>Lançamento gerado; <c>null</c> numa data ignorada antes de ser gerada.</summary>
    public Guid? TransactionId { get; private set; }

    /// <summary>Quando a ocorrência foi ignorada; <c>null</c> se não foi.</summary>
    public DateTimeOffset? SkippedAt { get; private set; }

    public bool IsSkipped => SkippedAt is not null;

    /// <summary>Usado pelo EF Core.</summary>
    private RecurrenceOccurrence()
    {
    }

    private RecurrenceOccurrence(Recurrence recurrence, DateOnly scheduledDate, DateTimeOffset now)
        : base(now)
    {
        UserId = recurrence.UserId;
        RecurrenceId = recurrence.Id;
        ScheduledDate = scheduledDate;
    }

    /// <summary>Ocorrência gerada, ligada ao lançamento previsto criado para ela (mesmo usuário).</summary>
    public static RecurrenceOccurrence Generated(Recurrence recurrence, DateOnly scheduledDate, Transaction transaction, DateTimeOffset now)
    {
        if (transaction.UserId != recurrence.UserId)
        {
            throw new DomainException("O lançamento não pertence ao usuário da recorrência.");
        }

        return new RecurrenceOccurrence(recurrence, scheduledDate, now) { TransactionId = transaction.Id };
    }

    /// <summary>
    /// Data futura ignorada antes de ser gerada: a ocorrência nasce ignorada, sem lançamento, e o índice único
    /// impede que essa data seja gerada depois.
    /// </summary>
    public static RecurrenceOccurrence SkippedInAdvance(Recurrence recurrence, DateOnly scheduledDate, DateTimeOffset now)
    {
        if (!recurrence.IsScheduledOn(scheduledDate))
        {
            throw new DomainException("A data não é uma das datas desta recorrência.");
        }

        if (recurrence.IsProcessed(scheduledDate))
        {
            throw new DomainException("Essa data já foi processada; ignore a ocorrência dela.");
        }

        return new RecurrenceOccurrence(recurrence, scheduledDate, now) { SkippedAt = now.ToUniversalTime() };
    }

    /// <summary>Marca como ignorada (o lançamento previsto, se houver, é cancelado por quem chama).</summary>
    public void Skip(DateTimeOffset now)
    {
        if (IsSkipped)
        {
            throw new DomainException("A ocorrência já foi ignorada.");
        }

        SkippedAt = now.ToUniversalTime();
    }
}
