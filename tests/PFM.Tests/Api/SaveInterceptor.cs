using Microsoft.EntityFrameworkCore.Diagnostics;

namespace PFM.Tests.Api;

/// <summary>Segura as próximas N gravações até todas chegarem ao SaveChanges, já com as leituras feitas.</summary>
internal sealed class SaveInterceptor : SaveChangesInterceptor
{
    private (TaskCompletionSource Arrived, TaskCompletionSource Release)? _pause;
    private TaskCompletionSource? _allArrived;
    private int _missing;

    public void HoldNext(int count)
    {
        _missing = count;
        _allArrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>Segura só a próxima gravação, até o teste liberar; as seguintes passam direto.</summary>
    public (Task Arrived, TaskCompletionSource Release) PauseNext()
    {
        var pause = (Arrived: new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
            Release: new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        _pause = pause;
        return (pause.Arrived.Task, pause.Release);
    }

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        if (_pause is { } pause)
        {
            _pause = null;
            pause.Arrived.SetResult();
            await pause.Release.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
        }

        if (_allArrived is { } arrived)
        {
            if (Interlocked.Decrement(ref _missing) == 0)
            {
                _allArrived = null;
                arrived.SetResult();
            }

            await arrived.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
        }

        return result;
    }
}
