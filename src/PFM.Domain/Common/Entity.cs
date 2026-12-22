namespace PFM.Domain.Common;

/// <summary>
/// Base das entidades do domínio: identidade Guid e data de criação em UTC.
/// </summary>
public abstract class Entity
{
    public Guid Id { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>Usado pelo EF Core ao materializar a entidade.</summary>
    protected Entity()
    {
    }

    protected Entity(DateTimeOffset createdAt)
    {
        Id = Guid.CreateVersion7();
        CreatedAt = createdAt.ToUniversalTime();
    }

    /// <summary>Para a entidade que divide o id com outra (relação um para um).</summary>
    protected Entity(Guid id, DateTimeOffset createdAt)
    {
        Id = id;
        CreatedAt = createdAt.ToUniversalTime();
    }
}
