namespace Acmebot.App.Services;

public interface IDistributedLock : IAsyncDisposable
{
    // Cancelled when the caller cancels or the distributed lock can no longer be maintained.
    CancellationToken CancellationToken { get; }
}
