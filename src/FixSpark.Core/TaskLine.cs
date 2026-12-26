namespace FixSpark.Core;

/// <summary>Zadania jedno po drugim, w kolejności dodania. Do użycia z jednego wątku.</summary>
public sealed class TaskLine
{
    private Task _last = Task.CompletedTask;

    public bool IsEmpty => _last.IsCompleted;

    /// <summary>Błąd zadania dostaje tylko ten, kto je dodał; następne idą dalej.</summary>
    public Task AddAsync(Func<Task> work)
    {
        return _last = RunAsync(_last);

        async Task RunAsync(Task previous)
        {
            await previous.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
            await work();
        }
    }
}
