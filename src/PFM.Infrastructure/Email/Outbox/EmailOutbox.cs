using Microsoft.EntityFrameworkCore;
using PFM.Infrastructure.Identity;
using PFM.Infrastructure.Persistence;

namespace PFM.Infrastructure.Email.Outbox;

/// <summary>
/// Registra e-mails para envio em segundo plano. O contexto é o MESMO da requisição: com <see cref="Add"/>, a mensagem
/// entra no próximo <c>SaveChanges</c> da operação, então as duas são gravadas juntas ou nenhuma é.
/// </summary>
internal sealed class EmailOutbox(AppDbContext dbContext, TimeProvider timeProvider, EmailOutboxSignal signal)
{
    /// <summary>
    /// Adiciona a mensagem sem gravar. Quem chama grava a operação e depois chama <see cref="NotifyCommitted"/>, ou
    /// <see cref="Discard"/> se ela não aconteceu.
    /// </summary>
    public EmailOutboxMessage Add(AppUser user, string purpose)
    {
        var message = EmailOutboxMessage.Create(
            user.Id, user.Email!, purpose, timeProvider.GetUtcNow(), AuthEmails.ValidityOf(purpose),
            AuthEmails.IsBoundToSecurityVersion(purpose) ? AccountSecurityVersion.Of(user) : null);
        dbContext.EmailOutbox.Add(message);
        return message;
    }

    /// <summary>A operação não foi gravada: a mensagem não pode ir junto com outra gravação desta requisição.</summary>
    public void Discard(EmailOutboxMessage message) => dbContext.Entry(message).State = EntityState.Detached;

    /// <summary>Acorda o worker. Se este aviso se perder, a consulta periódica encontra a mensagem.</summary>
    public void NotifyCommitted() => signal.Set();

    /// <summary>Grava uma mensagem que não faz parte de nenhuma outra gravação (ex.: código de login).</summary>
    public async Task EnqueueAsync(AppUser user, string purpose, CancellationToken cancellationToken)
    {
        Add(user, purpose);
        await dbContext.SaveChangesAsync(cancellationToken);
        NotifyCommitted();
    }
}

/// <summary>Avisa o worker (no mesmo processo) que há mensagem nova. Vários avisos seguidos valem por um.</summary>
internal sealed class EmailOutboxSignal : IDisposable
{
    private readonly SemaphoreSlim _semaphore = new(0, 1);

    public void Set()
    {
        try
        {
            _semaphore.Release();
        }
        catch (SemaphoreFullException)
        {
            // Já havia um aviso pendente.
        }
    }

    /// <summary>Espera um aviso ou o fim do prazo, o que vier primeiro.</summary>
    public Task WaitAsync(TimeSpan timeout, CancellationToken cancellationToken) => _semaphore.WaitAsync(timeout, cancellationToken);

    public void Dispose() => _semaphore.Dispose();
}
