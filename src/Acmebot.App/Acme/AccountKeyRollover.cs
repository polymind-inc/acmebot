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

    public static Task<string> RunAsync(IAcmeStateStore store, AcmeClient client, CancellationToken cancellationToken)
        => WithLockAsync(store, token => RolloverUnderLockAsync(store, client, token), cancellationToken);

    private static PreconditionException InconsistentState()
        => new("The account and signing key do not match the saved rollover. Check the account state before retrying.");

    private static void ValidatePromotedKey(Candidate candidate, Uri accountUrl, AccountKey key, AcmeSigner signer)
    {
        if (candidate.AccountUrl != accountUrl.OriginalString || candidate.Key?.KeyType != "ES384" ||
            key.KeyType != "ES384" || signer.Algorithm != "ES384")
        {
            throw InconsistentState();
        }

        using var expected = candidate.Key.GenerateSigner();
        if (expected.Algorithm != "ES384" || expected.GetThumbprint() != signer.GetThumbprint())
        {
            throw InconsistentState();
        }
    }

    internal static async Task ValidateStoredKeyAsync(IAcmeStateStore store, AccountDetails? account, AccountKey key,
        AcmeSigner signer, CancellationToken token)
    {
        // Accounts registered directly with ES384 have no rollover candidate.
        if (!await store.ExistsAsync(CandidatePath, token))
        {
            return;
        }

        var candidate = await store.LoadAsync<Candidate>(CandidatePath, token) ?? throw InconsistentState();
        ValidatePromotedKey(candidate, account?.Kid ?? throw InconsistentState(), key, signer);
    }

    internal static Task<AccountKey?> ReadPromotedKeyAsync(IAcmeStateStore store, AcmeAccountHandle previous,
        AcmeClient? verificationClient, CancellationToken cancellationToken)
    {
        // Wait for the writer to finish. A candidate alone cannot prove CA acceptance.
        return WithLockAsync<AccountKey?>(store, async token =>
        {
            var key = await store.LoadAsync<AccountKey>("account_key.json", token)
                ?? throw new PreconditionException("The ACME account exists, but its private key could not be found.");
            var account = await store.LoadAsync<AccountDetails>("account.json", token);
            var candidate = await store.LoadAsync<Candidate>(CandidatePath, token) ?? throw InconsistentState();
            if (account?.Kid?.OriginalString != previous.AccountUrl.OriginalString ||
                candidate.AccountUrl != previous.AccountUrl.OriginalString ||
                candidate.PreviousThumbprint != previous.Signer.GetThumbprint())
            {
                throw InconsistentState();
            }

            using var signer = key.GenerateSigner();
            if (signer.Algorithm == "ES384")
            {
                ValidatePromotedKey(candidate, previous.AccountUrl, key, signer);
                token.ThrowIfCancellationRequested();
                return key;
            }
            else if (key.KeyType == "ES384" || signer.GetThumbprint() != candidate.PreviousThumbprint)
            {
                throw InconsistentState();
            }
            else if (verificationClient is not null)
            {
                // Only a successful signed account read permits reuse of the old key.
                // Keep the host lock until the check finishes so recovery cannot race it.
                await VerifyPreviousKeyAsync(verificationClient, previous, token);
            }

            token.ThrowIfCancellationRequested();
            return null;
        }, cancellationToken);
    }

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
        var account = await store.LoadAsync<AccountDetails>("account.json", token);
        var current = await store.LoadAsync<AccountKey>("account_key.json", token);
        if (account is null || current is null)
        {
            throw new PreconditionException("Rollover requires an existing ACME account and its key. Check the account state.");
        }

        using var signer = current.GenerateSigner();
        if (signer.Algorithm == "ES384")
        {
            await ValidateStoredKeyAsync(store, account, current, signer, token);
            return signer.Algorithm;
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
