using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace PFM.Infrastructure.Identity;

/// <summary>Limites por usuário do reenvio de códigos: seção "Authentication:CodeResend".</summary>
public sealed class CodeResendOptions
{
    public const string SectionName = "Authentication:CodeResend";

    /// <summary>Intervalo mínimo entre dois envios do mesmo tipo de código para o mesmo usuário.</summary>
    public int MinIntervalSeconds { get; set; } = 60;

    /// <summary>Máximo de envios do mesmo tipo de código para o mesmo usuário em uma hora.</summary>
    public int MaxPerHour { get; set; } = 5;
}

/// <summary>
/// Limite por usuário (e por tipo de código) para os pedidos de reenvio, complementando o limite por IP:
/// impede usar o reenvio para lotar a caixa de alguém ou gastar a cota do SMTP a partir de vários IPs.
/// <para>
/// Todo envio de código conta (cadastro, login e reenvios), mas só o REENVIO é recusado: o envio original
/// sempre acontece. Fica em memória (IMemoryCache): com mais de uma instância da API, cada uma tem o seu
/// contador, e um reinício zera tudo.
/// </para>
/// </summary>
internal sealed class CodeResendLimiter(IMemoryCache cache, TimeProvider timeProvider, IOptions<CodeResendOptions> options)
{
    private static readonly TimeSpan Window = TimeSpan.FromHours(1);
    private readonly Lock _createLock = new();

    /// <summary>Registra um envio que já vai acontecer (cadastro, login).</summary>
    public void RecordSend(Guid userId, string purpose)
    {
        var history = GetHistory(userId, purpose);
        var now = timeProvider.GetUtcNow();
        lock (history)
        {
            history.Prune(now - Window);
            history.Sends.Enqueue(now);
        }
    }

    /// <summary>
    /// Confere os limites e, se o reenvio for permitido, já o registra (de forma atômica).
    /// <c>false</c>: menos de <see cref="CodeResendOptions.MinIntervalSeconds"/> desde o último envio ou
    /// <see cref="CodeResendOptions.MaxPerHour"/> envios na última hora.
    /// </summary>
    public bool TryAcquireResend(Guid userId, string purpose)
    {
        var limits = options.Value;
        var history = GetHistory(userId, purpose);
        var now = timeProvider.GetUtcNow();
        lock (history)
        {
            history.Prune(now - Window);
            if (history.Sends.Count >= limits.MaxPerHour
                || (history.Sends.Count > 0 && now - history.Sends.Last() < TimeSpan.FromSeconds(limits.MinIntervalSeconds)))
            {
                return false;
            }

            history.Sends.Enqueue(now);
            return true;
        }
    }

    private SendHistory GetHistory(Guid userId, string purpose)
    {
        var key = $"code-send:{purpose}:{userId:N}";
        if (cache.TryGetValue(key, out SendHistory? existing) && existing is not null)
        {
            return existing;
        }

        // GetOrCreate não é atômico: sem o lock, duas requisições simultâneas criariam históricos separados.
        lock (_createLock)
        {
            return cache.GetOrCreate(key, entry =>
            {
                // Some depois de uma hora sem envios: nada a limitar.
                entry.SlidingExpiration = Window;
                return new SendHistory();
            })!;
        }
    }

    private sealed class SendHistory
    {
        public Queue<DateTimeOffset> Sends { get; } = new();

        public void Prune(DateTimeOffset since)
        {
            while (Sends.Count > 0 && Sends.Peek() <= since)
            {
                Sends.Dequeue();
            }
        }
    }
}
