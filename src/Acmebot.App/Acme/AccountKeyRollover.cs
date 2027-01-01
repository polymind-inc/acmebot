using Acmebot.Acme;
using Acmebot.Acme.Models;

namespace Acmebot.App.Acme;

internal static class AccountKeyRollover
{
    internal const string CandidatePath = "account_key_rollover.json";

    private sealed class Candidate
    {
        public required string AccountUrl { get; init; }
        public required string PreviousThumbprint { get; init; }
        public required AccountKey Key { get; init; }
    }

    internal static async Task<bool> IsPendingAsync(IAcmeStateStore store, AcmeClientContext context, CancellationToken token)
    {
        if (context.Signer.Algorithm == "ES384")
        {
            return false;
        }

        var candidate = await store.LoadAsync<Candidate>(CandidatePath, token);
        return candidate is not null && candidate.AccountUrl == context.Account.AccountUrl.OriginalString &&
            candidate.PreviousThumbprint == context.Signer.GetThumbprint();
    }

    public static Task RunAsync(IAcmeStateStore store, AcmeClient client, CancellationToken cancellationToken)
        => WithLockAsync(store, token => RolloverUnderLockAsync(store, client, token), cancellationToken);

    internal static async Task<AccountKey?> ReadPromotedKeyAsync(IAcmeStateStore store, CancellationToken cancellationToken)
    {
        // Wait for the writer to finish. A candidate alone cannot prove CA acceptance.
        AccountKey? key = null;
        await WithLockAsync(store, async token =>
        {
            key = await store.LoadAsync<AccountKey>("account_key.json", token)
                ?? throw new PreconditionException("The ACME account exists, but its private key could not be found.");
            token.ThrowIfCancellationRequested();
        }, cancellationToken);

        return key?.KeyType == "ES384" ? key : null;
    }

    private static async Task WithLockAsync(IAcmeStateStore store, Func<CancellationToken, Task> operation, CancellationToken cancellationToken)
    {
        var stateLock = await store.AcquireLockAsync(cancellationToken);
        Exception? failure = null;
        try
        {
            await operation(stateLock.CancellationToken);
        }
        catch (Exception ex)
        {
            failure = ex;
            throw;
        }
        finally
        {
            try
            {
                await stateLock.DisposeAsync();
            }
            catch (Exception cleanup) when (failure is not null)
            {
                throw new AggregateException(failure, cleanup);
            }
        }
    }

    private static async Task RolloverUnderLockAsync(IAcmeStateStore store, AcmeClient client, CancellationToken token)
    {
        var account = await store.LoadAsync<AccountDetails>("account.json", token);
        var current = await store.LoadAsync<AccountKey>("account_key.json", token);
        if (account is null || current is null)
        {
            throw new PreconditionException("Rollover requires an existing ACME account and its key. Check the account state.");
        }

        using var signer = current.GenerateSigner();
        if (signer.Algorithm == "ES384")
        {
            return;
        }

        var directory = await client.GetDirectoryAsync(token);
        var candidate = await store.LoadAsync<Candidate>(CandidatePath, token);
        var recovering = candidate is not null;
        if (candidate is null)
        {
            RequireKeyChange(directory);
            candidate = new Candidate
            {
                AccountUrl = account.Kid.OriginalString,
                PreviousThumbprint = signer.GetThumbprint(),
                Key = AccountKey.CreateDefault()
            };

            // All retries and even a delayed lease owner must promote the same key.
            if (!await store.TryCreateAsync(candidate, CandidatePath, token))
            {
                throw new PreconditionException("Another worker prepared the rollover. Retry to resume it.");
            }
        }

        if (candidate.AccountUrl != account.Kid.OriginalString || candidate.PreviousThumbprint != signer.GetThumbprint())
        {
            throw new PreconditionException("The saved rollover belongs to a different account or key. Check the account state before retrying.");
        }

        using var next = candidate.Key.GenerateSigner();
        if (next.Algorithm != "ES384" || candidate.Key.KeyType != "ES384")
        {
            throw new PreconditionException("The saved rollover key is not P-384. Check the account state.");
        }

        if (!recovering || !await IsActiveAsync(client, next, account.Kid, token))
        {
            RequireKeyChange(directory);
            token.ThrowIfCancellationRequested();
            await client.ChangeAccountKeyAsync(account.ToAccountHandle(signer), next, token);
        }

        // The CA has committed the change. A disconnected caller or lost lease must
        // not interrupt promotion. Every worker writes the same create-only candidate.
        using var promotion = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await store.SaveAsync(candidate.Key, "account_key.json", promotion.Token);
    }

    private static void RequireKeyChange(AcmeDirectoryResource directory)
    {
        if (directory.KeyChange is null)
        {
            throw new PreconditionException("The CA does not advertise keyChange. Contact the CA about account key rollover.");
        }
    }

    private static async Task<bool> IsActiveAsync(AcmeClient client, AcmeSigner next, Uri accountUrl, CancellationToken token)
    {
        try
        {
            // onlyReturnExisting never registers a second account after an ambiguous response.
            var found = await client.FindAccountAsync(next, token);
            if (found.AccountUrl.OriginalString != accountUrl.OriginalString)
            {
                throw new PreconditionException("The CA associated the rollover key with another account. Contact the CA.");
            }

            return true;
        }
        catch (AcmeProtocolException ex) when (ex.Problem?.Type == AcmeProblemTypes.AccountDoesNotExist)
        {
            return false;
        }
    }
}
