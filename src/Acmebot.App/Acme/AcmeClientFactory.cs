using Acmebot.Acme;
using Acmebot.Acme.Models;
using Acmebot.App.Infrastructure;
using Acmebot.App.Options;

using Microsoft.Extensions.Options;

namespace Acmebot.App.Acme;

public sealed class AcmeClientFactory(IOptions<AcmebotOptions> options, IAcmeStateStore stateStore) : IDisposable
{
    private readonly AcmebotOptions _options = options.Value;
    private readonly Func<AcmeClient> _createClient = () => new AcmeClient(
        options.Value.Endpoint,
        new AcmeClientOptions { UserAgent = $"Acmebot/{Constants.ApplicationVersion}" });
    private readonly SemaphoreSlim _clientContextLock = new(1, 1);
    private volatile AcmeClientContext? _clientContext;
    private AcmeClientContext? _previousContext;
    private bool _disposed;

    internal AcmeClientFactory(IOptions<AcmebotOptions> options, IAcmeStateStore stateStore, Func<AcmeClient> createClient)
        : this(options, stateStore) => _createClient = createClient;

    public async Task<AcmeClientContext> CreateClientAsync(CancellationToken cancellationToken = default)
        => (await GetContextAsync(AccountAccess.Operation, cancellationToken)).Context;

    internal Task<(AcmeClientContext Context, bool Pending)> GetAccountInfoContextAsync(CancellationToken cancellationToken)
        => GetContextAsync(AccountAccess.AccountInfo, cancellationToken);

    private async Task<(AcmeClientContext Context, bool Pending)> GetContextAsync(AccountAccess access, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        AcmeClientContext context;
        await _clientContextLock.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            context = _clientContext ??= await CreateClientCoreAsync(cancellationToken);
        }
        finally
        {
            _clientContextLock.Release();
        }

        if (!await AccountKeyRollover.NeedsRefreshAsync(stateStore, context, cancellationToken))
        {
            // A concurrent borrower may have published the terminal context during the probe.
            return (_clientContext, false);
        }

        await _clientContextLock.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (context != _clientContext)
            {
                return (_clientContext, false);
            }

            var snapshot = await AccountKeyRollover.RefreshAsync(stateStore, context, access, cancellationToken);
            if (snapshot.State == AccountKeyState.Pending)
            {
                return (context, true);
            }

            var updated = await CreateClientCoreAsync(cancellationToken, snapshot);
            // Earlier borrowers may still use the previous context.
            _previousContext = context;
            _clientContext = updated;
            return (updated, false);
        }
        finally
        {
            _clientContextLock.Release();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _clientContextLock.Dispose();
        _clientContext?.Dispose();
        _previousContext?.Dispose();
    }

    internal async Task<string> RolloverAsync(CancellationToken cancellationToken)
    {
        using var client = _createClient();
        return await AccountKeyRollover.RunAsync(stateStore, client, cancellationToken);
    }

    private async Task<AcmeClientContext> CreateClientCoreAsync(CancellationToken cancellationToken, AccountKeySnapshot? snapshot = null)
    {
        var (account, accountKey) = snapshot is null
            ? await AccountKeySnapshot.ReadAccountAsync(stateStore, cancellationToken)
            : (snapshot.Account, snapshot.ActiveKey);

        AcmeSigner? signer = null;
        AcmeClient? client = null;

        try
        {
            // Established workers need no lock. When acquired, the lock must be disposed before
            // ownership of the client and signer passes to the caller.
            AcmeClientContext context;
            CancellationToken stateCancellationToken;

            var stateLock = account is null || accountKey is null
                ? await stateStore.AcquireLockAsync(cancellationToken)
                : null;
            Exception? initializationFailure = null;

            try
            {
                stateCancellationToken = stateLock?.CancellationToken ?? cancellationToken;

                if (stateLock is not null)
                {
                    // Another worker may have initialized state while this worker was waiting.
                    (account, accountKey) = await AccountKeySnapshot.ReadAccountAsync(stateStore, stateCancellationToken);
                }

                var contacts = GetContacts();
                var isNewAccountKey = false;

                if (accountKey is null)
                {
                    if (account is not null)
                    {
                        throw new PreconditionException("The ACME account exists, but its private key could not be found.");
                    }

                    accountKey = AccountKey.CreateDefault();
                    isNewAccountKey = true;
                }

                signer = accountKey.GenerateSigner();
                if (snapshot is null)
                {
                    await AccountKeySnapshot.ValidateInitialAsync(stateStore, account, accountKey, signer, stateCancellationToken);
                }

                client = _createClient();

                var directory = await client.GetDirectoryAsync(stateCancellationToken);
                AcmeAccountHandle accountHandle;

                if (account is null)
                {
                    var externalAccountBinding = CreateExternalAccountBinding();

                    if (externalAccountBinding is null && (directory.Metadata?.ExternalAccountRequired ?? false))
                    {
                        throw new PreconditionException("This ACME endpoint requires External Account Binding (EAB). Configure EAB credentials and try again.");
                    }

                    // Creation must be atomic even if this worker resumes after its lease has expired.
                    // Never register with a key that lost a race to another initializer.
                    if (isNewAccountKey && !await stateStore.TryCreateAsync(accountKey, "account_key.json", stateCancellationToken))
                    {
                        throw new InvalidOperationException("The ACME account key was created by another worker. Retry initialization to use the existing account key.");
                    }

                    accountHandle = await client.CreateAccountAsync(
                        signer,
                        new AcmeNewAccountRequest
                        {
                            Contact = contacts,
                            TermsOfServiceAgreed = true
                        },
                        externalAccountBinding,
                        stateCancellationToken);
                    account = AccountDetails.FromAccountHandle(accountHandle, directory.Metadata?.TermsOfService);

                    await stateStore.SaveAsync(account, "account.json", stateCancellationToken);
                }
                else
                {
                    accountHandle = account.ToAccountHandle(signer);
                }

                context = new AcmeClientContext
                {
                    Client = client,
                    Directory = directory,
                    Signer = signer,
                    Account = accountHandle
                };
            }
            catch (Exception ex)
            {
                initializationFailure = ex;
                throw;
            }
            finally
            {
                if (stateLock is not null)
                {
                    try
                    {
                        await stateLock.DisposeAsync();
                    }
                    catch (Exception disposalFailure) when (initializationFailure is not null)
                    {
                        throw new AggregateException(initializationFailure, disposalFailure);
                    }
                }
            }

            stateCancellationToken.ThrowIfCancellationRequested();
            cancellationToken.ThrowIfCancellationRequested();

            return context;
        }
        catch
        {
            // Same order as AcmeClientContext.Dispose().
            signer?.Dispose();
            client?.Dispose();

            throw;
        }
    }

    private AcmeExternalAccountBindingOptions? CreateExternalAccountBinding()
    {
        var binding = _options.ExternalAccountBinding;
        if (binding is null || string.IsNullOrEmpty(binding.KeyId) || string.IsNullOrEmpty(binding.HmacKey))
        {
            return null;
        }

        return AcmeExternalAccountBindingOptions.FromBase64Url(
            binding.KeyId,
            binding.HmacKey,
            binding.Algorithm);
    }

    private string[] GetContacts() => [$"mailto:{_options.Contacts}"];
}
