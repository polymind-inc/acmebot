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

    public Task<AcmeClientContext> CreateClientAsync(CancellationToken cancellationToken = default)
        => GetContextAsync(forAccountInfo: false, cancellationToken);

    // Recovery must remain accessible even when the CA has already retired the old key.
    internal Task<AcmeClientContext> GetAccountInfoContextAsync(CancellationToken cancellationToken)
        => GetContextAsync(forAccountInfo: true, cancellationToken);

    private async Task<AcmeClientContext> GetContextAsync(bool forAccountInfo, CancellationToken cancellationToken)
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

        // The candidate is created before keyChange and retained after promotion.
        // Each borrower checks for itself, including the first one after initialization.
        if (context.Signer.Algorithm == "ES384" ||
            !await stateStore.ExistsAsync(AccountKeyRollover.CandidatePath, cancellationToken))
        {
            // Another borrower may already have published the terminal context
            // while this caller was waiting for its storage response.
            return _clientContext;
        }

        await _clientContextLock.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_clientContext.Signer.Algorithm != "ES384" &&
                await AccountKeyRollover.ReadPromotedKeyAsync(stateStore, _clientContext.Account,
                    forAccountInfo ? null : _clientContext.Client, cancellationToken) is { } promoted)
            {
                var account = AccountDetails.FromAccountHandle(_clientContext.Account);
                var updated = await InitializeClientAsync(account, promoted, cancellationToken);
                // Earlier borrowers may still use the previous context.
                _previousContext = _clientContext;
                _clientContext = updated;
            }

            return _clientContext;
        }
        finally
        {
            _clientContextLock.Release();
        }
    }

    internal Task<bool> IsRolloverPendingAsync(AcmeClientContext context, CancellationToken token)
        => AccountKeyRollover.IsPendingAsync(stateStore, context, token);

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

    private async Task<AcmeClientContext> CreateClientCoreAsync(CancellationToken cancellationToken)
    {
        var account = await stateStore.LoadAsync<AccountDetails>("account.json", cancellationToken);
        var accountKey = await stateStore.LoadAsync<AccountKey>("account_key.json", cancellationToken);
        return await InitializeClientAsync(account, accountKey, cancellationToken);
    }

    private async Task<AcmeClientContext> InitializeClientAsync(AccountDetails? account, AccountKey? accountKey, CancellationToken cancellationToken)
    {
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
                    account = await stateStore.LoadAsync<AccountDetails>("account.json", stateCancellationToken);
                    accountKey = await stateStore.LoadAsync<AccountKey>("account_key.json", stateCancellationToken);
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
                if (account is null || signer.Algorithm == "ES384")
                {
                    await AccountKeyRollover.ValidateStoredKeyAsync(stateStore, account, accountKey, signer, stateCancellationToken);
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
