using Acmebot.Acme.Models;
using Acmebot.App.Acme;

namespace Acmebot.App.Tests;

internal sealed class ExistingAccountStore : IAcmeStateStore
{
    private readonly AccountKey _key = AccountKey.CreateDefault();

    public Task<TState?> LoadAsync<TState>(string path, CancellationToken cancellationToken = default)
    {
        if (path == AccountKeyRollover.CandidatePath)
        {
            return Task.FromResult(default(TState));
        }

        object state = path == "account_key.json" ? _key : new AccountDetails
        {
            Kid = new Uri("https://acme.example/account/1"),
            Payload = new AcmeAccountResource { Status = AcmeAccountStatuses.Valid }
        };
        return Task.FromResult((TState?)state);
    }

    public Task<IAcmeStateStoreLock> AcquireLockAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<bool> TryCreateAsync<TState>(TState value, string path, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task SaveAsync<TState>(TState value, string path, CancellationToken cancellationToken = default) => throw new NotSupportedException();
}
