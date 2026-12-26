using System.Collections.Concurrent;
using System.Runtime.CompilerServices;

namespace FixSpark.Tests;

/// <summary>
/// Jeden wątek jak wątek okna w WPF. Po „await ui” dalszy ciąg testu i wszystko, co czeka w ViewModelach,
/// działa po kolei w tym wątku.
/// </summary>
internal sealed class UiThread : SynchronizationContext, IDisposable
{
    private readonly BlockingCollection<Action> _work = [];

    public UiThread() => new Thread(Run) { IsBackground = true }.Start();

    public override void Post(SendOrPostCallback d, object? state)
    {
        try
        {
            _work.Add(() => d(state));
        }
        catch (InvalidOperationException)
        {
            // Test już się skończył.
        }
    }

    /// <summary>Jak ShowDialog w WPF: wywołana w wątku okna czeka, a wątek okna dalej pracuje.</summary>
    public void PumpUntil(Func<bool> isTrue)
    {
        for (var i = 0; !isTrue(); i++)
        {
            Assert.True(i < 1000, "Nie doczekano się");
            if (_work.TryTake(out var action, 10))
            {
                action();
            }
        }
    }

    public Awaiter GetAwaiter() => new(this);

    public void Dispose() => _work.CompleteAdding();

    private void Run()
    {
        SetSynchronizationContext(this);
        foreach (var action in _work.GetConsumingEnumerable())
        {
            action();
        }
    }

    public readonly struct Awaiter(UiThread ui) : INotifyCompletion
    {
        public bool IsCompleted => Current == ui;

        public void OnCompleted(Action continuation) => ui.Post(_ => continuation(), null);

        public void GetResult()
        {
        }
    }
}
