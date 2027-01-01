using Acmebot.Acme;

namespace Acmebot.App.Acme;

internal enum AccountKeyState
{
    Legacy,
    Pending,
    Completed
}

internal sealed class AccountKeyCandidate
{
    public required string AccountUrl { get; init; }
    public required string PreviousThumbprint { get; init; }
    public required AccountKey Key { get; init; }
}

// Derived from the existing state files. Never persist a second source of truth.
internal sealed class AccountKeySnapshot
{
    internal const string CandidatePath = "account_key_rollover.json";

    private AccountKeySnapshot(AccountDetails account, AccountKey activeKey, AccountKeyState state, AccountKey? candidateKey)
    {
        Account = account;
        ActiveKey = activeKey;
        State = state;
        CandidateKey = candidateKey;
    }

    public AccountDetails Account { get; }
    public AccountKey ActiveKey { get; }
    public AccountKeyState State { get; }
    public AccountKey? CandidateKey { get; }

    // Initialization can encounter incomplete state before obtaining the host lock.
    public static async Task<(AccountDetails? Account, AccountKey? Key)> ReadAccountAsync(IAcmeStateStore store, CancellationToken token)
        => (await store.LoadAsync<AccountDetails>("account.json", token),
            await store.LoadAsync<AccountKey>("account_key.json", token));

    // Callers hold the host lock. A refresh must still belong to the cached account.
    public static async Task<AccountKeySnapshot> LoadAsync(IAcmeStateStore store, CancellationToken token,
        AcmeAccountHandle? previous = null)
    {
        var (account, key) = await ReadAccountAsync(store, token);
        if (account is null || key is null)
        {
            throw new PreconditionException("Rollover requires an existing ACME account and its key. Check the account state.");
        }

        using var signer = key.GenerateSigner();
        // Refresh already observed the marker. An unreadable candidate must not
        // be interpreted as permission to prepare a different key.
        var candidate = previous is not null || await store.ExistsAsync(CandidatePath, token)
            ? await ReadCandidateAsync(store, token)
            : null;
        if (previous is not null && (previous.AccountUrl.OriginalString != account.Kid?.OriginalString ||
            previous.Signer.GetThumbprint() != candidate?.PreviousThumbprint))
        {
            throw InconsistentState();
        }

        var state = Validate(account, key, signer, candidate);
        return new AccountKeySnapshot(account, key, state, candidate?.Key);
    }

    public static async Task ValidateInitialAsync(IAcmeStateStore store, AccountDetails? account, AccountKey key,
        AcmeSigner signer, CancellationToken token)
    {
        // Legacy contexts are checked under the host lock before their first use.
        if (account is not null && signer.Algorithm != "ES384")
        {
            return;
        }

        if (await store.ExistsAsync(CandidatePath, token))
        {
            var candidate = await ReadCandidateAsync(store, token);
            Validate(account ?? throw InconsistentState(), key, signer, candidate);
        }
    }

    private static async Task<AccountKeyCandidate> ReadCandidateAsync(IAcmeStateStore store, CancellationToken token)
        => await store.LoadAsync<AccountKeyCandidate>(CandidatePath, token) ?? throw InconsistentState();

    private static AccountKeyState Validate(AccountDetails account, AccountKey key, AcmeSigner signer, AccountKeyCandidate? candidate)
    {
        var completed = signer.Algorithm == "ES384";
        if (candidate is null)
        {
            return completed ? AccountKeyState.Completed : AccountKeyState.Legacy;
        }

        if (account.Kid is null || candidate.AccountUrl != account.Kid.OriginalString || candidate.Key?.KeyType != "ES384" ||
            completed != (key.KeyType == "ES384"))
        {
            throw InconsistentState();
        }

        using var next = candidate.Key.GenerateSigner();
        var expected = completed ? next.GetThumbprint() : candidate.PreviousThumbprint;
        if (next.Algorithm != "ES384" || signer.GetThumbprint() != expected)
        {
            throw InconsistentState();
        }

        return completed ? AccountKeyState.Completed : AccountKeyState.Pending;
    }

    private static PreconditionException InconsistentState()
        => new("The account and signing key do not match the saved rollover. Check the account state before retrying.");
}
