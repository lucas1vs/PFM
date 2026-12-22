using PFM.Domain.Common;

namespace PFM.Domain.SavingsBoxes;

/// <summary>
/// Um encerramento da caixinha; <see cref="Entity.CreatedAt"/> é a data dele. Nunca é apagado: reabrir só marca
/// <see cref="ReopenedAt"/>, e um novo encerramento cria outro registro (como o fechamento do orçamento).
/// </summary>
public sealed class SavingsBoxClosure : Entity, IUserOwned
{
    public Guid UserId { get; private set; }

    Guid? IUserOwned.UserId => UserId;

    public Guid SavingsBoxId { get; private set; }

    public DateTimeOffset? ReopenedAt { get; private set; }

    /// <summary>Usado pelo EF Core.</summary>
    private SavingsBoxClosure()
    {
    }

    internal SavingsBoxClosure(SavingsBox box, DateTimeOffset closedAt)
        : base(closedAt)
    {
        UserId = box.UserId;
        SavingsBoxId = box.Id;
    }

    internal void Reopen(SavingsBox box, DateTimeOffset now)
    {
        if (box.Id != SavingsBoxId || ReopenedAt is not null)
        {
            throw new DomainException("Este não é o encerramento atual da caixinha.");
        }

        ReopenedAt = now.ToUniversalTime();
    }
}
