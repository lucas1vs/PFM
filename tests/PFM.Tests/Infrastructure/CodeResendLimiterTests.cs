using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using PFM.Infrastructure.Identity;

namespace PFM.Tests.Infrastructure;

/// <summary>C12: limite por usuário no reenvio de códigos (60 s entre envios, 5 por hora).</summary>
public sealed class CodeResendLimiterTests : IDisposable
{
    private const string Confirmation = "email-confirmation";
    private const string Login = "login-code";

    private readonly ManualTimeProvider _time = new();
    private readonly MemoryCache _cache = new(new MemoryCacheOptions());
    private readonly CodeResendLimiter _limiter;
    private readonly Guid _user = Guid.NewGuid();

    public CodeResendLimiterTests() =>
        _limiter = new CodeResendLimiter(_cache, _time, Options.Create(new CodeResendOptions { MinIntervalSeconds = 60, MaxPerHour = 5 }));

    public void Dispose() => _cache.Dispose();

    [Fact]
    public void Reenvio_MenosDe60sDepoisDoEnvio_EhRecusado()
    {
        _limiter.RecordSend(_user, Confirmation);
        _time.Advance(TimeSpan.FromSeconds(59));

        Assert.False(_limiter.TryAcquireResend(_user, Confirmation));

        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.True(_limiter.TryAcquireResend(_user, Confirmation));
    }

    [Fact]
    public void Reenvio_RecusadoNaoContaComoEnvio()
    {
        _limiter.RecordSend(_user, Confirmation);
        _time.Advance(TimeSpan.FromSeconds(30));
        Assert.False(_limiter.TryAcquireResend(_user, Confirmation));

        // O intervalo conta a partir do último envio REAL (t=0), não da tentativa recusada (t=30).
        _time.Advance(TimeSpan.FromSeconds(30));
        Assert.True(_limiter.TryAcquireResend(_user, Confirmation));
    }

    [Fact]
    public void NoMaximo5EnviosPorHora_ELiberaQuandoOMaisAntigoSaiDaJanela()
    {
        _limiter.RecordSend(_user, Login);
        for (var i = 0; i < 4; i++)
        {
            _time.Advance(TimeSpan.FromSeconds(61));
            Assert.True(_limiter.TryAcquireResend(_user, Login));
        }

        _time.Advance(TimeSpan.FromMinutes(10));
        Assert.False(_limiter.TryAcquireResend(_user, Login)); // 5 na última hora

        // O primeiro envio (t=0) sai da janela de 1 hora.
        _time.SetUtcNow(_time.Start + TimeSpan.FromHours(1) + TimeSpan.FromSeconds(1));
        Assert.True(_limiter.TryAcquireResend(_user, Login));
    }

    [Fact]
    public void Limites_SaoSeparadosPorUsuarioEPorTipoDeCodigo()
    {
        _limiter.RecordSend(_user, Confirmation);

        Assert.True(_limiter.TryAcquireResend(_user, Login));
        Assert.True(_limiter.TryAcquireResend(Guid.NewGuid(), Confirmation));
        Assert.False(_limiter.TryAcquireResend(_user, Confirmation));
    }

    [Fact]
    public async Task ReenviosSimultaneos_SoUmPassa()
    {
        var results = await Task.WhenAll(Enumerable.Range(0, 20)
            .Select(_ => Task.Run(() => _limiter.TryAcquireResend(_user, Confirmation))));

        Assert.Equal(1, results.Count(allowed => allowed));
    }

    private sealed class ManualTimeProvider : TimeProvider
    {
        public DateTimeOffset Start { get; } = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

        private DateTimeOffset _now;

        public ManualTimeProvider() => _now = Start;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;

        public void SetUtcNow(DateTimeOffset value) => _now = value;
    }
}
