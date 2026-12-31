using Acmebot.App.Services;

namespace Acmebot.App.Tests;

internal sealed class TestLockProvider(Action? onAcquire = null, Action? onDispose = null, CancellationToken lockLost = default) : IDistributedLockProvider
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public IDistributedLock? Current { get; private set; }

    public async Task<IDistributedLock> AcquireAsync(string name, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        onAcquire?.Invoke();
        await _gate.WaitAsync(cancellationToken);
        return Current = new Handle(_gate, onDispose, CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lockLost));
    }

    private sealed class Handle(SemaphoreSlim gate, Action? onDispose, CancellationTokenSource cancellation) : IDistributedLock
    {
        private bool _disposed;

        public CancellationToken CancellationToken { get; } = cancellation.Token;

        public ValueTask DisposeAsync()
        {
            if (!_disposed)
            {
                _disposed = true;
                cancellation.Dispose();
                gate.Release();
                onDispose?.Invoke();
            }

            return ValueTask.CompletedTask;
        }
    }
}
