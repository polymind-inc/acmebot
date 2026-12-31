namespace Acmebot.App.Services;

public interface IDistributedLockProvider
{
    Task<IDistributedLock> AcquireAsync(string name, CancellationToken cancellationToken = default);
}
