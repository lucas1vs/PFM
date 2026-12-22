using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace PFM.Tests.Api;

/// <summary>
/// Para uma requisição entre duas consultas, para outra gravar nesse intervalo. Só vale para o primeiro contexto que fizer a
/// consulta procurada, e uma vez só: as outras requisições (e uma nova tentativa da mesma) passam direto.
/// </summary>
internal sealed class QueryPause : DbCommandInterceptor
{
    private Plan? _plan;

    public (Task Paused, TaskCompletionSource Release) PauseAfter(string text, int count)
    {
        var plan = new Plan(text, count);
        _plan = plan;
        return (plan.Paused.Task, plan.Release);
    }

    public override async ValueTask<DbDataReader> ReaderExecutedAsync(
        DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
    {
        if (_plan is { } plan && command.CommandText.Contains(plan.Text, StringComparison.Ordinal)
            && (plan.Context ??= eventData.Context) == eventData.Context && --plan.Missing == 0)
        {
            _plan = null;
            plan.Paused.SetResult();
            await plan.Release.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
        }

        return result;
    }

    private sealed class Plan(string text, int count)
    {
        public string Text => text;

        public int Missing { get; set; } = count;

        public DbContext? Context { get; set; }

        public TaskCompletionSource Paused { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
