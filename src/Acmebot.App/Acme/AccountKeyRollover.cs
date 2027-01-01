using Acmebot.Acme;
using Acmebot.Acme.Models;

namespace Acmebot.App.Acme;

internal enum AccountAccess
{
    Operation,
    AccountInfo
}

internal static class AccountKeyRollover
{
    public static Task<string> RunAsync(IAcmeStateStore store, AcmeClient client, CancellationToken cancellationToken)
        => WithLockAsync(store, token => RolloverUnderLockAsync(store, client, token), cancellationToken);

    // Every legacy borrower probes independently. The candidate is created before
    // keyChange and retained after promotion, so ES384 is the only terminal state.
    public static async Task<bool> NeedsRefreshAsync(IAcmeStateStore store, AcmeClientContext context, CancellationToken token)
        => context.Signer.Algorithm != "ES384" && await store.ExistsAsync(AccountKeySnapshot.CandidatePath, token);

    public static Task<AccountKeySnapshot> RefreshAsync(IAcmeStateStore store, AcmeClientContext context,
        AccountAccess access, CancellationToken cancellationToken)
        => WithLockAsync(store, async token =>
        {
            var snapshot = await AccountKeySnapshot.LoadAsync(store, token, context.Account);
            if (snapshot.State == AccountKeyState.Pending && access == AccountAccess.Operation)
            {
                // Recovery must remain accessible even if the previous key has been retired.
                await VerifyPreviousKeyAsync(context.Client, context.Account, token);
            }

            token.ThrowIfCancellationRequested();
            return snapshot;
        }, cancellationToken);

    private static async Task VerifyPreviousKeyAsync(AcmeClient client, AcmeAccountHandle previous, CancellationToken token)
    {
        const string message = "Could not verify the previous account key. Resume account key rollover before retrying.";
        try
        {
            var account = await client.GetAccountAsync(previous, token);
            if (account.Account.Status != AcmeAccountStatuses.Valid)
            {
                throw new PreconditionException(message);
            }
        }
        catch (AcmeProtocolException)
        {
            throw new PreconditionException(message);
        }
    }

    private static async Task<T> WithLockAsync<T>(IAcmeStateStore store, Func<CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken)
    {
        var stateLock = await store.AcquireLockAsync(cancellationToken);
        Exception? failure = null;
        try
        {
            return await operation(stateLock.CancellationToken);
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

    private static async Task<string> RolloverUnderLockAsync(IAcmeStateStore store, AcmeClient client, CancellationToken token)
    {
        var snapshot = await AccountKeySnapshot.LoadAsync(store, token);
        using var signer = snapshot.ActiveKey.GenerateSigner();
        if (snapshot.State == AccountKeyState.Completed)
        {
            return signer.Algorithm;
        }

        var directory = await client.GetDirectoryAsync(token);
        var candidate = snapshot.CandidateKey;
        if (candidate is null)
        {
            RequireKeyChange(directory);
            var prepared = new AccountKeyCandidate
            {
                AccountUrl = snapshot.Account.Kid.OriginalString,
                PreviousThumbprint = signer.GetThumbprint(),
                Key = AccountKey.CreateDefault()
            };
            if (!await store.TryCreateAsync(prepared, AccountKeySnapshot.CandidatePath, token))
            {
                throw new PreconditionException("Another worker prepared the rollover. Retry to resume it.");
            }
            candidate = prepared.Key;
        }

        using var next = candidate.GenerateSigner();
        if (snapshot.State == AccountKeyState.Legacy || !await IsActiveAsync(client, next, snapshot.Account.Kid, token))
        {
            RequireKeyChange(directory);
            token.ThrowIfCancellationRequested();
            await client.ChangeAccountKeyAsync(snapshot.Account.ToAccountHandle(signer), next, token);
        }

        // Once accepted, persist the same candidate even if the caller or lease is lost.
        using var promotion = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await store.SaveAsync(candidate, "account_key.json", promotion.Token);
        return next.Algorithm;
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
