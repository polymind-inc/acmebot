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
    private AcmeClientContext? _clientContext;
    private AcmeClientContext? _previousContext;
    private bool _disposed;

    internal AcmeClientFactory(IOptions<AcmebotOptions> options, IAcmeStateStore stateStore, Func<AcmeClient> createClient)
        : this(options, stateStore) => _createClient = createClient;

    public async Task<AcmeClientContext> CreateClientAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        await _clientContextLock.WaitAsync(cancellationToken);

        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            // ES384 is the terminal state of this one-way migration. Other workers may
            // have promoted the key since this worker cached its signer.
            if (_clientContext is { Signer.Algorithm: not "ES384" } cached &&
                (await stateStore.LoadAsync<AccountKey>("account_key.json", cancellationToken))?.KeyType == "ES384")
            {
                var updated = await CreateClientCoreAsync(cancellationToken);
                // Activities that already borrowed the old context may still be using it.
                _previousContext = cached;
                _clientContext = updated;
            }

            return _clientContext ??= await CreateClientCoreAsync(cancellationToken);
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

    internal async Task RolloverAsync(CancellationToken cancellationToken)
    {
        using var client = _createClient();
        await AccountKeyRollover.RunAsync(stateStore, client, cancellationToken);
    }

    private async Task<AcmeClientContext> CreateClientCoreAsync(CancellationToken cancellationToken)
    {
        var account = await stateStore.LoadAsync<AccountDetails>("account.json", cancellationToken);
        var accountKey = await stateStore.LoadAsync<AccountKey>("account_key.json", cancellationToken);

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
