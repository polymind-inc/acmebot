using System.Buffers.Text;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using Acmebot.Acme;
using Acmebot.App.Acme;
using Acmebot.App.Options;

using Xunit;

namespace Acmebot.App.Tests;

public sealed class AcmeClientFactoryTests
{
    [Fact]
    public async Task CreateClientAsync_ConcurrentFactories_RegisterOneAccountAndReuseKey()
    {
        using var state = new TestStateDirectory();
        using var handler = new AccountHandler { PauseRegistration = true };
        using var httpClient = new HttpClient(handler);
        using var firstFactory = CreateFactory(new FileSystemAcmeStateStore(state.Path), httpClient);
        using var secondFactory = CreateFactory(new FileSystemAcmeStateStore(state.Path), httpClient);
        var first = firstFactory.CreateClientAsync(TestContext.Current.CancellationToken);

        try
        {
            await handler.Registering.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.True(File.Exists(System.IO.Path.Combine(state.Path, "account_key.json")));

            var second = secondFactory.CreateClientAsync(TestContext.Current.CancellationToken);

            Assert.False(second.IsCompleted);
            handler.Proceed.TrySetResult();

            var contexts = await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

            Assert.Equal(1, handler.RegistrationCount);
            Assert.Equal(contexts[0].Account.AccountUrl, contexts[1].Account.AccountUrl);
            Assert.Equal(contexts[0].Signer.GetThumbprint(), contexts[1].Signer.GetThumbprint());
            Assert.Same(contexts[0], await firstFactory.CreateClientAsync(TestContext.Current.CancellationToken));
        }
        finally
        {
            handler.Proceed.TrySetResult();
            await first;
        }
    }

    [Fact]
    public async Task CreateClientAsync_WithCompleteState_DoesNotAcquireInitializationLock()
    {
        using var state = new TestStateDirectory();
        var store = new FileSystemAcmeStateStore(state.Path);
        using var handler = new AccountHandler();
        using var httpClient = new HttpClient(handler);
        using var firstFactory = CreateFactory(store, httpClient);
        var first = await firstFactory.CreateClientAsync(TestContext.Current.CancellationToken);
        using var secondFactory = CreateFactory(new LockRejectingStore(store), httpClient);

        var second = await secondFactory.CreateClientAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, handler.RegistrationCount);
        Assert.Equal(first.Signer.GetThumbprint(), second.Signer.GetThumbprint());
    }

    [Fact]
    public async Task CreateClientAsync_WithExistingAccountAndLegacyEcJson_ReusesAccountAndKey()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var parameters = key.ExportParameters(includePrivateParameters: true);
        var export = JsonSerializer.Serialize(new
        {
            HashSize = 256,
            D = parameters.D,
            X = parameters.Q.X,
            Y = parameters.Q.Y
        });

        var signature = await SignWithExistingAccountAsync("ES256", export);

        Assert.True(key.VerifyData("account test"u8, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
    }

    [Fact]
    public async Task CreateClientAsync_WithExistingAccountAndLegacyRsaXml_ReusesAccountAndKey()
    {
        using var key = RSA.Create(2048);

        var signature = await SignWithExistingAccountAsync("RS256", key.ToXmlString(includePrivateParameters: true));

        Assert.True(key.VerifyData("account test"u8, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
    }

    [Theory]
    [InlineData("ES256")]
    [InlineData("RS256")]
    public async Task CreateClientAsync_WithPersistedKey_ReusesOriginalKey(string keyType)
    {
        using var state = new TestStateDirectory();
        var store = new FileSystemAcmeStateStore(state.Path);
        using AsymmetricAlgorithm key = keyType == "ES256" ? ECDsa.Create(ECCurve.NamedCurves.nistP256) : RSA.Create(2048);
        var original = new AccountKey { KeyType = keyType, KeyExport = key.ExportPkcs8PrivateKeyPem() };
        await store.SaveAsync(original, "account_key.json", TestContext.Current.CancellationToken);
        using var signer = original.GenerateSigner();
        using var handler = new AccountHandler();
        using var httpClient = new HttpClient(handler);
        using var factory = CreateFactory(store, httpClient);

        var context = await factory.CreateClientAsync(TestContext.Current.CancellationToken);

        Assert.Equal(keyType, context.Signer.Algorithm);
        Assert.Equal(signer.GetThumbprint(), context.Signer.GetThumbprint());
        var persisted = await store.LoadAsync<AccountKey>("account_key.json", TestContext.Current.CancellationToken);
        Assert.NotNull(persisted);
        Assert.Equal(original.KeyType, persisted.KeyType);
        Assert.True(original.KeyExport == persisted.KeyExport);
    }

    [Fact]
    public async Task CreateClientAsync_WhenSavingAccountFails_RetryUsesPersistedKey()
    {
        using var state = new TestStateDirectory();
        var store = new FailingAccountStore(new FileSystemAcmeStateStore(state.Path));
        using var handler = new AccountHandler { VerifyEs384Signatures = true };
        using var httpClient = new HttpClient(handler);
        using var factory = CreateFactory(store, httpClient);

        await Assert.ThrowsAsync<IOException>(() => factory.CreateClientAsync(TestContext.Current.CancellationToken));

        var persisted = await store.LoadAsync<AccountKey>("account_key.json", TestContext.Current.CancellationToken);
        Assert.NotNull(persisted);
        Assert.Equal("ES384", persisted.KeyType);
        Assert.Single(handler.RegistrationKeys);
        Assert.False(File.Exists(System.IO.Path.Combine(state.Path, "account.json")));

        var context = await factory.CreateClientAsync(TestContext.Current.CancellationToken);

        Assert.Equal(2, handler.RegistrationCount);
        Assert.Equal("ES384", context.Signer.Algorithm);
        Assert.Equal(handler.RegistrationKeys[0], handler.RegistrationKeys[1]);
        Assert.Equal(new Uri("https://acme.example/accounts/1"), context.Account.AccountUrl);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CreateClientAsync_WhenLockDisposalFailsOrCancels_DisposesUnreturnedClientAndCanRetry(bool cancels)
    {
        using var state = new TestStateDirectory();
        using var handler = new AccountHandler();
        using var httpClient = new HttpClient(handler);
        using var firstClient = new AcmeClient(httpClient, new Uri("https://acme.example/directory"));
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var failure = new IOException("Could not dispose the account lock.");
        var store = new LockDisposalStore(new FileSystemAcmeStateStore(state.Path), cancels ? cancellation.Cancel : () => throw failure);
        var clientCount = 0;
        using var factory = CreateFactory(store, httpClient, () => ++clientCount == 1
            ? firstClient
            : new AcmeClient(httpClient, new Uri("https://acme.example/directory")));

        if (cancels)
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => factory.CreateClientAsync(cancellation.Token));
        }
        else
        {
            var error = await Assert.ThrowsAsync<IOException>(() => factory.CreateClientAsync(cancellation.Token));
            Assert.Same(failure, error);
        }

        await Assert.ThrowsAsync<ObjectDisposedException>(() => firstClient.GetDirectoryAsync(TestContext.Current.CancellationToken));

        var context = await factory.CreateClientAsync(TestContext.Current.CancellationToken);

        Assert.NotSame(firstClient, context.Client);
        Assert.Equal(1, handler.RegistrationCount);
    }

    [Fact]
    public async Task CreateClientAsync_WhenInitializationAndLockDisposalFail_PreservesBothFailures()
    {
        using var state = new TestStateDirectory();
        using var handler = new AccountHandler();
        using var httpClient = new HttpClient(handler);
        using var client = new AcmeClient(httpClient, new Uri("https://acme.example/directory"));
        var disposalFailure = new InvalidOperationException("Could not dispose the account lock.");
        var store = new LockDisposalStore(new FailingAccountStore(new FileSystemAcmeStateStore(state.Path)), () => throw disposalFailure);
        using var factory = CreateFactory(store, httpClient, () => client);
        var cancellationToken = TestContext.Current.CancellationToken;

        var error = await Assert.ThrowsAsync<AggregateException>(() => factory.CreateClientAsync(cancellationToken));

        Assert.Collection(error.InnerExceptions,
            failure => Assert.Equal("Simulated failure after ACME registration.", Assert.IsType<IOException>(failure).Message),
            failure => Assert.Same(disposalFailure, failure));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => client.GetDirectoryAsync(cancellationToken));
    }

    [Fact]
    public async Task CreateClientAsync_WhenWaitingIsCancelled_LeavesOwnerStateUsable()
    {
        using var state = new TestStateDirectory();
        var store = new FileSystemAcmeStateStore(state.Path);
        var owner = await store.AcquireLockAsync(TestContext.Current.CancellationToken);
        using var handler = new AccountHandler();
        using var httpClient = new HttpClient(handler);
        using var factory = CreateFactory(new FileSystemAcmeStateStore(state.Path), httpClient);
        using var cancellation = new CancellationTokenSource();

        try
        {
            var waiting = factory.CreateClientAsync(cancellation.Token);
            await cancellation.CancelAsync();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
            Assert.Equal(0, handler.RegistrationCount);
        }
        finally
        {
            await owner.DisposeAsync();
        }

        await factory.CreateClientAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, handler.RegistrationCount);
    }

    [Fact]
    public async Task CreateClientAsync_WhenLockIsLost_CancelsRegistrationAndDoesNotCacheClient()
    {
        using var state = new TestStateDirectory();
        using var lostLock = new CancellationTokenSource();
        var store = new CancellingStore(new FileSystemAcmeStateStore(state.Path), lostLock.Token);
        using var handler = new AccountHandler { PauseRegistration = true };
        using var httpClient = new HttpClient(handler);
        using var factory = CreateFactory(store, httpClient);
        var initializing = factory.CreateClientAsync(TestContext.Current.CancellationToken);

        await handler.Registering.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        await lostLock.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => initializing);
        Assert.False(File.Exists(System.IO.Path.Combine(state.Path, "account.json")));

        // The failed initializer released its lock and retained the key for a different worker.
        handler.Proceed.TrySetResult();
        using var retryFactory = CreateFactory(new FileSystemAcmeStateStore(state.Path), httpClient);
        await retryFactory.CreateClientAsync(TestContext.Current.CancellationToken);

        Assert.Equal(handler.RegistrationKeys[0], handler.RegistrationKeys[1]);
    }

    [Fact]
    public async Task CreateClientAsync_WhenExpiredOwnerResumes_DoesNotOverwriteWinningKey()
    {
        using var state = new TestStateDirectory();
        var store = new FileSystemAcmeStateStore(state.Path);
        var pausedStore = new PausedKeyStore(store);
        using var handler = new AccountHandler();
        using var httpClient = new HttpClient(handler);
        using var expiredFactory = CreateFactory(pausedStore, httpClient);
        using var winningFactory = CreateFactory(store, httpClient);
        var initializing = expiredFactory.CreateClientAsync(TestContext.Current.CancellationToken);

        try
        {
            await pausedStore.KeyWritePending.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

            // Model expiration before the old worker's renewal loop detects the lost lock.
            var expiredLock = Assert.IsAssignableFrom<IAcmeStateStoreLock>(pausedStore.StateLock);
            await expiredLock.DisposeAsync();
            Assert.False(expiredLock.CancellationToken.IsCancellationRequested);

            var winner = await winningFactory.CreateClientAsync(TestContext.Current.CancellationToken);
            var keyPath = System.IO.Path.Combine(state.Path, "account_key.json");
            var accountPath = System.IO.Path.Combine(state.Path, "account.json");
            var winningKey = await File.ReadAllBytesAsync(keyPath, TestContext.Current.CancellationToken);
            var winningAccount = await File.ReadAllBytesAsync(accountPath, TestContext.Current.CancellationToken);

            pausedStore.Resume.TrySetResult();
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => initializing);

            Assert.Contains("created by another worker", error.Message);
            Assert.Equal(winningKey, await File.ReadAllBytesAsync(keyPath, TestContext.Current.CancellationToken));
            Assert.Equal(winningAccount, await File.ReadAllBytesAsync(accountPath, TestContext.Current.CancellationToken));
            Assert.Equal(1, handler.RegistrationCount);

            var retry = await expiredFactory.CreateClientAsync(TestContext.Current.CancellationToken);

            Assert.Equal(winner.Signer.GetThumbprint(), retry.Signer.GetThumbprint());
            Assert.Equal(winner.Account.AccountUrl, retry.Account.AccountUrl);
            Assert.Equal(1, handler.RegistrationCount);
        }
        finally
        {
            pausedStore.Resume.TrySetResult();

            try
            {
                await initializing;
            }
            catch (InvalidOperationException)
            {
                // The expired initializer is expected to abort when the winning key already exists.
            }
        }
    }

    private static async Task<byte[]> SignWithExistingAccountAsync(string keyType, string keyExport)
    {
        const string accountJson = """
            {"Kid":"https://acme.example/accounts/42","Payload":{"status":"valid","contact":["mailto:original@example.com"]}}
            """;
        var keyJson = JsonSerializer.Serialize(new { KeyType = keyType, KeyExport = keyExport });
        using var state = new TestStateDirectory();
        Directory.CreateDirectory(state.Path);
        var accountPath = Path.Join(state.Path, "account.json");
        var keyPath = Path.Join(state.Path, "account_key.json");
        var cancellationToken = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(accountPath, accountJson, cancellationToken);
        await File.WriteAllTextAsync(keyPath, keyJson, cancellationToken);
        var store = new LockRejectingStore(new FileSystemAcmeStateStore(state.Path));
        using var handler = new AccountHandler();
        using var httpClient = new HttpClient(handler);
        using var factory = CreateFactory(store, httpClient);

        var context = await factory.CreateClientAsync(cancellationToken);

        Assert.Equal(0, handler.RegistrationCount);
        Assert.Equal(new Uri("https://acme.example/accounts/42"), context.Account.AccountUrl);
        Assert.Equal("mailto:original@example.com", Assert.Single(context.Account.Account.Contact!));
        Assert.Same(context.Signer, context.Account.Signer);
        Assert.Equal(keyType, context.Signer.Algorithm);
        Assert.Equal(accountJson, await File.ReadAllTextAsync(accountPath, cancellationToken));
        Assert.True(keyJson == await File.ReadAllTextAsync(keyPath, cancellationToken));
        return context.Signer.SignData("account test"u8);
    }

    private static AcmeClientFactory CreateFactory(IAcmeStateStore store, HttpClient httpClient, Func<AcmeClient>? createClient = null)
    {
        var options = Microsoft.Extensions.Options.Options.Create(new AcmebotOptions
        {
            Endpoint = new Uri("https://acme.example/directory"),
            Contacts = "admin@example.com",
            VaultBaseUrl = "https://vault.example/"
        });

        return new AcmeClientFactory(options, store, createClient ?? (() => new AcmeClient(httpClient, options.Value.Endpoint)));
    }

    private static async Task<FileSystemAcmeStateStore> CreateLegacyStoreAsync(TestStateDirectory state)
    {
        var token = TestContext.Current.CancellationToken;
        var store = new FileSystemAcmeStateStore(state.Path);
        using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await store.SaveAsync(new AccountKey { KeyType = "ES256", KeyExport = ec.ExportPkcs8PrivateKeyPem() }, "account_key.json", token);
        await File.WriteAllTextAsync(Path.Join(state.Path, "account.json"),
            """{"Kid":"https://acme.example/accounts/1","Payload":{"status":"valid"}}""", token);
        return store;
    }

    [Fact]
    public async Task Rollover_AccountRequestSignedWithDifferentP384KeyIsRejected()
    {
        using var state = new TestStateDirectory();
        var token = TestContext.Current.CancellationToken;
        var store = await CreateLegacyStoreAsync(state);
        using var http = new HttpClient(new AccountHandler { SupportsRollover = true });
        using var factory = CreateFactory(store, http);
        var original = await factory.CreateClientAsync(token);
        await factory.RolloverAsync(token);

        // Exercise the simulated CA independently of local state validation.
        using var unrelated = AccountKey.CreateDefault().GenerateSigner();
        var account = AccountDetails.FromAccountHandle(original.Account).ToAccountHandle(unrelated);
        var error = await Assert.ThrowsAsync<AcmeProtocolException>(() => original.Client.GetAccountAsync(account, token));
        Assert.Equal(HttpStatusCode.Forbidden, error.StatusCode);
    }

    [Theory]
    [InlineData("account_key.json")]
    [InlineData("account.json")]
    [InlineData("account_key_rollover.json")]
    public async Task Rollover_InconsistentStateIsRejectedBeforePublishingSigner(string path)
    {
        using var state = new TestStateDirectory();
        var token = TestContext.Current.CancellationToken;
        var store = await CreateLegacyStoreAsync(state);
        using var handler = new AccountHandler { SupportsRollover = true };
        using var http = new HttpClient(handler);
        using var cached = CreateFactory(store, http);
        var original = await cached.CreateClientAsync(token);
        await cached.RolloverAsync(token);

        var file = Path.Join(state.Path, path);
        var valid = await File.ReadAllTextAsync(file, token);
        if (path == "account_key.json")
        {
            await store.SaveAsync(AccountKey.CreateDefault(), path, token);
        }
        else
        {
            var wrongAccount = valid.Replace(original.Account.AccountUrl.OriginalString, "https://acme.example/accounts/2", StringComparison.Ordinal);
            await File.WriteAllTextAsync(file, wrongAccount, token);
        }

        using var restarted = CreateFactory(store, http);
        await Assert.ThrowsAsync<PreconditionException>(() => cached.CreateClientAsync(token));
        await Assert.ThrowsAsync<PreconditionException>(() => restarted.CreateClientAsync(token));
        await Assert.ThrowsAsync<PreconditionException>(() => restarted.RolloverAsync(token));
        Assert.Equal(1, handler.Changes);

        await File.WriteAllTextAsync(file, valid, token);
        foreach (var factory in new[] { cached, restarted })
        {
            var updated = await factory.CreateClientAsync(token);
            await updated.Client.GetAccountAsync(updated.Account, token);
        }
    }

    [Fact]
    public async Task Rollover_RejectsCandidateBoundToDifferentPreviousSigner()
    {
        using var state = new TestStateDirectory();
        var token = TestContext.Current.CancellationToken;
        var store = await CreateLegacyStoreAsync(state);
        using var http = new HttpClient(new AccountHandler { SupportsRollover = true });
        using var factory = CreateFactory(store, http);
        var original = await factory.CreateClientAsync(token);
        await factory.RolloverAsync(token);

        var path = Path.Join(state.Path, AccountKeySnapshot.CandidatePath);
        var valid = await File.ReadAllTextAsync(path, token);
        var unrelated = valid.Replace(original.Signer.GetThumbprint(), "different", StringComparison.Ordinal);
        await File.WriteAllTextAsync(path, unrelated, token);
        await Assert.ThrowsAsync<PreconditionException>(() => factory.CreateClientAsync(token));
    }

    [Fact]
    public async Task Rollover_ConcurrentWorkersChangeOnceAndRefreshCachedSigners()
    {
        using var state = new TestStateDirectory();
        var token = TestContext.Current.CancellationToken;
        var store = await CreateLegacyStoreAsync(state);
        using var handler = new AccountHandler { SupportsRollover = true };
        using var http = new HttpClient(handler);
        using var first = CreateFactory(store, http);
        using var second = CreateFactory(new FileSystemAcmeStateStore(state.Path), http);
        var before = await second.CreateClientAsync(token);
        Assert.Equal("ES256", before.Signer.Algorithm);

        await Task.WhenAll(first.RolloverAsync(token), second.RolloverAsync(token));

        Assert.Equal(1, handler.Changes);
        Assert.Equal(0, handler.RegistrationCount);
        var updated = await second.CreateClientAsync(token);
        Assert.Equal(before.Account.AccountUrl, updated.Account.AccountUrl);
        Assert.Equal("ES384", updated.Account.Signer.Algorithm);
        Assert.Equal(updated.Signer.GetThumbprint(), (await first.CreateClientAsync(token)).Signer.GetThumbprint());
        await updated.Client.GetAccountAsync(updated.Account, token);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Rollover_RetryAfterLostResponseUsesSameCandidate(bool accepted)
    {
        using var state = new TestStateDirectory();
        var token = TestContext.Current.CancellationToken;
        var store = await CreateLegacyStoreAsync(state);
        using var handler = new AccountHandler { SupportsRollover = true, Interrupt = true, Accepted = accepted };
        using var http = new HttpClient(handler);
        using var first = CreateFactory(store, http);
        await Assert.ThrowsAsync<HttpRequestException>(() => first.RolloverAsync(token));
        if (accepted)
        {
            await Assert.ThrowsAsync<PreconditionException>(() => first.CreateClientAsync(token));
        }
        else
        {
            Assert.Equal("ES256", (await first.CreateClientAsync(token)).Signer.Algorithm);
        }

        Assert.Equal(1, handler.LegacyChecks);

        using var retry = CreateFactory(store, http);
        await retry.RolloverAsync(token);
        Assert.Equal(accepted ? 1 : 2, handler.Changes);
        Assert.Equal(1, handler.Lookups);
        Assert.Equal(0, handler.RegistrationCount);
        var updated = await first.CreateClientAsync(token);
        Assert.Equal("ES384", updated.Signer.Algorithm);
        Assert.Equal("https://acme.example/accounts/1", updated.Account.AccountUrl.OriginalString);
    }

    [Fact]
    public async Task Rollover_MalformedSuccessCanBeRecoveredWithoutAnotherKeyChange()
    {
        using var state = new TestStateDirectory();
        var token = TestContext.Current.CancellationToken;
        var store = await CreateLegacyStoreAsync(state);
        using var handler = new AccountHandler { SupportsRollover = true, MalformedChange = true, Accepted = true };
        using var http = new HttpClient(handler);
        using var factory = CreateFactory(store, http);

        await Assert.ThrowsAsync<AcmeProtocolException>(() => factory.RolloverAsync(token));
        await Assert.ThrowsAsync<PreconditionException>(() => factory.CreateClientAsync(token));
        var info = await factory.GetAccountInfoContextAsync(token);
        Assert.True(info.Pending);
        Assert.Equal("ES384", await factory.RolloverAsync(token));
        Assert.Equal("ES384", await factory.RolloverAsync(token));
        Assert.Equal(1, handler.Changes);
        Assert.Equal(1, handler.Lookups);
        var updated = await factory.CreateClientAsync(token);
        await updated.Client.GetAccountAsync(updated.Account, token);
    }

    [Fact]
    public async Task Rollover_UnsupportedDirectoryLeavesExistingAccountUntouched()
    {
        using var state = new TestStateDirectory();
        var token = TestContext.Current.CancellationToken;
        var store = await CreateLegacyStoreAsync(state);
        using var http = new HttpClient(new AccountHandler());
        using var factory = CreateFactory(store, http);
        var error = await Assert.ThrowsAsync<PreconditionException>(() => factory.RolloverAsync(token));
        Assert.Contains("keyChange", error.Message);
        Assert.False(File.Exists(Path.Join(state.Path, "account_key_rollover.json")));
        Assert.Equal("ES256", (await factory.CreateClientAsync(token)).Signer.Algorithm);
    }

    [Theory]
    [InlineData("https://acme.example/accounts/1", true)]
    [InlineData("https://acme.example/accounts/2", false)]
    public async Task Rollover_AfterSaveFailureOnlyPromotesKeyForOriginalAccount(string location, bool matches)
    {
        using var state = new TestStateDirectory();
        var token = TestContext.Current.CancellationToken;
        var store = await CreateLegacyStoreAsync(state);
        using var handler = new AccountHandler { SupportsRollover = true, Accepted = true, LookupUrl = new Uri(location) };
        using var http = new HttpClient(handler);
        using var first = CreateFactory(new FailingAccountStore(store, "account_key.json"), http);
        await Assert.ThrowsAsync<IOException>(() => first.RolloverAsync(token));
        await Assert.ThrowsAsync<PreconditionException>(() => first.CreateClientAsync(token));
        var (old, _) = await first.GetAccountInfoContextAsync(token);
        Assert.Equal("ES256", old.Signer.Algorithm);

        handler.SupportsRollover = false;
        using var retry = CreateFactory(store, http);
        var restarted = await retry.GetAccountInfoContextAsync(token);
        Assert.Null(restarted.Context.Directory.KeyChange);
        Assert.True(restarted.Pending);
        if (matches)
        {
            await retry.RolloverAsync(token);
            Assert.Equal("ES384", (await first.CreateClientAsync(token)).Signer.Algorithm);
            Assert.False((await retry.GetAccountInfoContextAsync(token)).Pending);
        }
        else
        {
            await Assert.ThrowsAsync<PreconditionException>(() => retry.RolloverAsync(token));
            await Assert.ThrowsAsync<PreconditionException>(() => retry.CreateClientAsync(token));
            Assert.Equal(old.Signer.GetThumbprint(), (await retry.GetAccountInfoContextAsync(token)).Context.Signer.GetThumbprint());
        }

        Assert.Equal(1, handler.Changes);
        Assert.Equal(1, handler.Lookups);
    }

    [Fact]
    public async Task Rollover_RequestCancelledDuringPromotionStillSavesAcceptedKey()
    {
        using var state = new TestStateDirectory();
        var token = TestContext.Current.CancellationToken;
        var store = await CreateLegacyStoreAsync(state);
        using var request = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var handler = new AccountHandler { SupportsRollover = true };
        using var http = new HttpClient(handler);
        using var factory = CreateFactory(new ObservedStore(store) { OnSave = request.Cancel }, http);

        await factory.RolloverAsync(request.Token);

        Assert.True(request.IsCancellationRequested);
        Assert.Equal(1, handler.Changes);
        Assert.Equal("ES384", (await factory.CreateClientAsync(token)).Signer.Algorithm);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rollover_DuringClientAcquisitionDoesNotPublishStaleSigner(bool cached)
    {
        using var state = new TestStateDirectory();
        var token = TestContext.Current.CancellationToken;
        var backing = await CreateLegacyStoreAsync(state);
        var reader = new ObservedStore(backing);
        using var http = new HttpClient(new AccountHandler { SupportsRollover = true });
        using var factory = CreateFactory(reader, http);
        using var writer = CreateFactory(backing, http);
        if (cached)
        {
            await factory.CreateClientAsync(token);
        }

        reader.PauseAt = cached ? PausePoint.BeforeProbe : PausePoint.AfterKeyRead;
        var acquiring = factory.CreateClientAsync(token);
        try
        {
            await reader.Paused.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            await writer.RolloverAsync(token);
        }
        finally
        {
            reader.Proceed.TrySetResult();
        }

        var current = await acquiring;
        Assert.Equal("ES384", current.Account.Signer.Algorithm);
        Assert.Same(current, await factory.CreateClientAsync(token));
        await current.Client.GetAccountAsync(current.Account, token);
    }

    [Fact]
    public async Task CachedClients_DoNotReuseAnEarlierCallersNegativeCheck()
    {
        using var state = new TestStateDirectory();
        var token = TestContext.Current.CancellationToken;
        var backing = await CreateLegacyStoreAsync(state);
        var reader = new ObservedStore(backing);
        using var http = new HttpClient(new AccountHandler { SupportsRollover = true });
        using var factory = CreateFactory(reader, http);
        using var writer = CreateFactory(backing, http);
        await factory.CreateClientAsync(token);

        reader.PauseAt = PausePoint.AfterProbe;
        var first = factory.CreateClientAsync(token);
        try
        {
            await reader.Paused.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            await writer.RolloverAsync(token);
            var second = await factory.CreateClientAsync(token).WaitAsync(TimeSpan.FromSeconds(5), token);
            Assert.Equal("ES384", second.Signer.Algorithm);
        }
        finally
        {
            reader.Proceed.TrySetResult();
        }

        Assert.Equal("ES384", (await first).Signer.Algorithm);
    }

    [Fact]
    public async Task CachedClients_WaitForAcceptedKeyToBeSaved()
    {
        using var state = new TestStateDirectory();
        var token = TestContext.Current.CancellationToken;
        var backing = await CreateLegacyStoreAsync(state);
        var store = new ObservedStore(backing) { PauseAt = PausePoint.BeforeSave };
        using var http = new HttpClient(new AccountHandler { SupportsRollover = true });
        using var factory = CreateFactory(backing, http);
        using var writer = CreateFactory(store, http);
        await factory.CreateClientAsync(token);
        var rollover = writer.RolloverAsync(token);
        await store.Paused.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
        using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(token);
        try
        {
            var waiting = factory.CreateClientAsync(cancelled.Token);
            Assert.False(waiting.IsCompleted);
            await cancelled.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        }
        finally
        {
            store.Proceed.TrySetResult();
        }

        await rollover;
        Assert.Equal("ES384", (await factory.CreateClientAsync(token)).Signer.Algorithm);
    }

    [Fact]
    public async Task CachedClients_CheckForRolloverWithoutReadingPrivateKeys()
    {
        using var state = new TestStateDirectory();
        var token = TestContext.Current.CancellationToken;
        var store = new ObservedStore(await CreateLegacyStoreAsync(state));
        using var http = new HttpClient(new AccountHandler());
        using var factory = CreateFactory(store, http);
        var cached = await factory.CreateClientAsync(token);
        Assert.Same(cached, await factory.CreateClientAsync(token));
        Assert.Equal(1, store.KeyReads);
        Assert.Equal(2, store.Probes);
    }

    [Fact]
    public async Task Snapshot_DerivesStateFromExistingFilesWithoutWritingAStateField()
    {
        using var state = new TestStateDirectory();
        var token = TestContext.Current.CancellationToken;
        var store = await CreateLegacyStoreAsync(state);
        await using var stateLock = await store.AcquireLockAsync(token);
        var legacy = await AccountKeySnapshot.LoadAsync(store, token);
        Assert.Equal(AccountKeyState.Legacy, legacy.State);
        Assert.Null(legacy.CandidateKey);

        using var previous = legacy.ActiveKey.GenerateSigner();
        var next = AccountKey.CreateDefault();
        var original = JsonSerializer.Serialize(new
        {
            AccountUrl = legacy.Account.Kid.OriginalString,
            PreviousThumbprint = previous.GetThumbprint(),
            Key = next
        });
        var path = Path.Join(state.Path, "account_key_rollover.json");
        await File.WriteAllTextAsync(path, original, token);
        var pending = await AccountKeySnapshot.LoadAsync(store, token);
        Assert.Equal(AccountKeyState.Pending, pending.State);
        Assert.NotNull(pending.CandidateKey);

        await store.SaveAsync(next, "account_key.json", token);
        var completed = await AccountKeySnapshot.LoadAsync(store, token);
        Assert.Equal(AccountKeyState.Completed, completed.State);
        Assert.True(original == await File.ReadAllTextAsync(path, token));
    }

    [Fact]
    public async Task AccountInfo_ReadsCandidateOncePerTransitionAndSkipsChecksAfterPromotion()
    {
        using var state = new TestStateDirectory();
        var token = TestContext.Current.CancellationToken;
        var backing = await CreateLegacyStoreAsync(state);
        var reader = new ObservedStore(backing);
        using var handler = new AccountHandler { SupportsRollover = true, Interrupt = true, Accepted = true };
        using var http = new HttpClient(handler);
        using var factory = CreateFactory(reader, http);
        using var writer = CreateFactory(backing, http);

        var legacy = await factory.GetAccountInfoContextAsync(token);
        Assert.False(legacy.Pending);
        Assert.Equal(0, reader.CandidateReads);

        await Assert.ThrowsAsync<HttpRequestException>(() => writer.RolloverAsync(token));
        var pending = await factory.GetAccountInfoContextAsync(token);
        Assert.True(pending.Pending);
        Assert.Equal(1, reader.CandidateReads);
        Assert.Equal(0, handler.LegacyChecks);

        await writer.RolloverAsync(token);
        var completed = await factory.GetAccountInfoContextAsync(token);
        Assert.False(completed.Pending);
        Assert.Equal("ES384", completed.Context.Signer.Algorithm);
        Assert.Same(completed.Context, await factory.CreateClientAsync(token));
        Assert.Equal(2, reader.CandidateReads);
        Assert.Equal(3, reader.KeyReads);
        Assert.Equal(3, reader.Probes);
    }

    [Fact]
    public async Task Refresh_MissingKeyAndLockReleaseFailurePreservesBothErrors()
    {
        using var state = new TestStateDirectory();
        using var missing = new TestStateDirectory();
        using var http = new HttpClient(new AccountHandler());
        using var factory = CreateFactory(await CreateLegacyStoreAsync(state), http);
        var token = TestContext.Current.CancellationToken;
        var previous = await factory.CreateClientAsync(token);
        var cleanup = new IOException("Release failed.");
        var store = new LockDisposalStore(new FileSystemAcmeStateStore(missing.Path), () => throw cleanup);
        var failure = await Assert.ThrowsAsync<AggregateException>(() =>
            AccountKeyRollover.RefreshAsync(store, previous, AccountAccess.AccountInfo, token));
        Assert.Collection(failure.InnerExceptions,
            error => Assert.IsType<PreconditionException>(error),
            error => Assert.Same(cleanup, error));
    }

    private enum PausePoint { None, AfterKeyRead, BeforeProbe, AfterProbe, BeforeSave }

    private sealed class ObservedStore(IAcmeStateStore inner) : IAcmeStateStore
    {
        public Action? OnSave { get; init; }
        public PausePoint PauseAt { get; set; }
        public int CandidateReads;
        public int KeyReads;
        public int Probes;

        public async Task<bool> ExistsAsync(string path, CancellationToken cancellationToken = default)
        {
            await PauseOnceAsync(PausePoint.BeforeProbe, cancellationToken);
            Interlocked.Increment(ref Probes);
            var exists = await inner.ExistsAsync(path, cancellationToken);
            await PauseOnceAsync(PausePoint.AfterProbe, cancellationToken);
            return exists;
        }

        private async Task PauseOnceAsync(PausePoint point, CancellationToken token)
        {
            if (PauseAt == point && Paused.TrySetResult())
            {
                await Proceed.Task.WaitAsync(token);
            }
        }

        public TaskCompletionSource Paused { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Proceed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<IAcmeStateStoreLock> AcquireLockAsync(CancellationToken cancellationToken = default) => inner.AcquireLockAsync(cancellationToken);

        public async Task<TState?> LoadAsync<TState>(string path, CancellationToken cancellationToken = default)
        {
            var result = await inner.LoadAsync<TState>(path, cancellationToken);
            if (path == AccountKeySnapshot.CandidatePath)
            {
                Interlocked.Increment(ref CandidateReads);
            }
            if (path == "account_key.json")
            {
                Interlocked.Increment(ref KeyReads);
                await PauseOnceAsync(PausePoint.AfterKeyRead, cancellationToken);
            }

            return result;
        }

        public Task<bool> TryCreateAsync<TState>(TState value, string path, CancellationToken cancellationToken = default) => inner.TryCreateAsync(value, path, cancellationToken);

        public async Task SaveAsync<TState>(TState value, string path, CancellationToken cancellationToken = default)
        {
            OnSave?.Invoke();
            await PauseOnceAsync(PausePoint.BeforeSave, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            await inner.SaveAsync(value, path, cancellationToken);
        }
    }

    [Fact]
    public async Task AccountDirectory_RefreshDetectsNewKeyChangeCapability()
    {
        using var state = new TestStateDirectory();
        var token = TestContext.Current.CancellationToken;
        var store = await CreateLegacyStoreAsync(state);
        using var handler = new AccountHandler();
        using var http = new HttpClient(handler);
        using var factory = CreateFactory(store, http);
        var context = await factory.CreateClientAsync(token);
        Assert.Null(context.Directory.KeyChange);
        handler.SupportsRollover = true;
        var directory = await context.Client.RefreshDirectoryAsync(token);
        var item = Functions.Http.GetAccount.CreateAccountItem(context, new Uri("https://acme.example/directory"), directory: directory);
        Assert.True(item.KeyChangeSupported);
        Assert.False((await factory.GetAccountInfoContextAsync(token)).Pending);
    }

    private sealed class TestStateDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"acmebot-account-{Guid.NewGuid():N}");

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
    }

    private sealed class FailingAccountStore(IAcmeStateStore inner, string failPath = "account.json") : IAcmeStateStore
    {
        private bool _failSave = true;

        public Task<IAcmeStateStoreLock> AcquireLockAsync(CancellationToken cancellationToken = default) => inner.AcquireLockAsync(cancellationToken);

        public Task<TState?> LoadAsync<TState>(string path, CancellationToken cancellationToken = default) => inner.LoadAsync<TState>(path, cancellationToken);

        public Task<bool> TryCreateAsync<TState>(TState value, string path, CancellationToken cancellationToken = default) => inner.TryCreateAsync(value, path, cancellationToken);

        public Task SaveAsync<TState>(TState value, string path, CancellationToken cancellationToken = default)
        {
            if (path == failPath && _failSave)
            {
                _failSave = false;
                throw new IOException("Simulated failure after ACME registration.");
            }

            return inner.SaveAsync(value, path, cancellationToken);
        }
    }

    private sealed class LockRejectingStore(IAcmeStateStore inner) : IAcmeStateStore
    {
        public Task<IAcmeStateStoreLock> AcquireLockAsync(CancellationToken cancellationToken = default) => throw new InvalidOperationException("Complete account state must not acquire a lock.");

        public Task<TState?> LoadAsync<TState>(string path, CancellationToken cancellationToken = default) => inner.LoadAsync<TState>(path, cancellationToken);

        public Task<bool> TryCreateAsync<TState>(TState value, string path, CancellationToken cancellationToken = default) => inner.TryCreateAsync(value, path, cancellationToken);

        public Task SaveAsync<TState>(TState value, string path, CancellationToken cancellationToken = default) => inner.SaveAsync(value, path, cancellationToken);
    }

    private sealed class LockDisposalStore(IAcmeStateStore inner, Action onDispose) : IAcmeStateStore
    {
        public async Task<IAcmeStateStoreLock> AcquireLockAsync(CancellationToken cancellationToken = default)
            => new NotifyingLock(await inner.AcquireLockAsync(cancellationToken), onDispose);

        public Task<TState?> LoadAsync<TState>(string path, CancellationToken cancellationToken = default) => inner.LoadAsync<TState>(path, cancellationToken);

        public Task<bool> TryCreateAsync<TState>(TState value, string path, CancellationToken cancellationToken = default) => inner.TryCreateAsync(value, path, cancellationToken);

        public Task SaveAsync<TState>(TState value, string path, CancellationToken cancellationToken = default) => inner.SaveAsync(value, path, cancellationToken);

        private sealed class NotifyingLock(IAcmeStateStoreLock inner, Action onDispose) : IAcmeStateStoreLock
        {
            private readonly CancellationTokenSource _cancellation = CancellationTokenSource.CreateLinkedTokenSource(inner.CancellationToken);

            public CancellationToken CancellationToken => _cancellation.Token;

            public async ValueTask DisposeAsync()
            {
                // Match the Blob lock, disconnecting its token before the caller cancels.
                _cancellation.Dispose();
                await inner.DisposeAsync();
                onDispose();
            }
        }
    }

    private sealed class CancellingStore(IAcmeStateStore inner, CancellationToken lockLost) : IAcmeStateStore
    {
        public async Task<IAcmeStateStoreLock> AcquireLockAsync(CancellationToken cancellationToken = default)
        {
            var stateLock = await inner.AcquireLockAsync(cancellationToken);

            return new CancellingLock(stateLock, lockLost);
        }

        public Task<TState?> LoadAsync<TState>(string path, CancellationToken cancellationToken = default) => inner.LoadAsync<TState>(path, cancellationToken);

        public Task<bool> TryCreateAsync<TState>(TState value, string path, CancellationToken cancellationToken = default) => inner.TryCreateAsync(value, path, cancellationToken);

        public Task SaveAsync<TState>(TState value, string path, CancellationToken cancellationToken = default) => inner.SaveAsync(value, path, cancellationToken);

        private sealed class CancellingLock(IAcmeStateStoreLock inner, CancellationToken lockLost) : IAcmeStateStoreLock
        {
            private readonly CancellationTokenSource _cancellation = CancellationTokenSource.CreateLinkedTokenSource(inner.CancellationToken, lockLost);

            public CancellationToken CancellationToken => _cancellation.Token;

            public async ValueTask DisposeAsync()
            {
                await inner.DisposeAsync();
                _cancellation.Dispose();
            }
        }
    }

    private sealed class PausedKeyStore(IAcmeStateStore inner) : IAcmeStateStore
    {
        public IAcmeStateStoreLock? StateLock { get; private set; }
        public TaskCompletionSource KeyWritePending { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<IAcmeStateStoreLock> AcquireLockAsync(CancellationToken cancellationToken = default)
        {
            StateLock = await inner.AcquireLockAsync(cancellationToken);

            return StateLock;
        }

        public Task<TState?> LoadAsync<TState>(string path, CancellationToken cancellationToken = default) => inner.LoadAsync<TState>(path, cancellationToken);

        public async Task<bool> TryCreateAsync<TState>(TState value, string path, CancellationToken cancellationToken = default)
        {
            await WaitBeforeKeyWriteAsync(path, cancellationToken);

            return await inner.TryCreateAsync(value, path, cancellationToken);
        }

        public async Task SaveAsync<TState>(TState value, string path, CancellationToken cancellationToken = default)
        {
            await WaitBeforeKeyWriteAsync(path, cancellationToken);
            await inner.SaveAsync(value, path, cancellationToken);
        }

        private async Task WaitBeforeKeyWriteAsync(string path, CancellationToken cancellationToken)
        {
            if (path == "account_key.json")
            {
                KeyWritePending.TrySetResult();
                await Resume.Task.WaitAsync(cancellationToken);
            }
        }
    }

    private sealed class AccountHandler : HttpMessageHandler
    {
        public bool SupportsRollover { get; set; }
        public bool Interrupt { get; init; }
        public bool MalformedChange { get; init; }
        public bool Accepted { get; init; }
        public Uri LookupUrl { get; init; } = new("https://acme.example/accounts/1");
        public int Changes;
        public int Lookups;
        public int LegacyChecks;
        private string? _candidate;
        public bool PauseRegistration { get; init; }
        public bool VerifyEs384Signatures { get; init; }
        public int RegistrationCount;
        public List<string> RegistrationKeys { get; } = [];
        public TaskCompletionSource Registering { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Proceed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        private static bool VerifyEs384Signature(JsonElement message, JsonElement header, JsonElement jwk)
        {
            Assert.Equal("ES384", header.GetProperty("alg").GetString());
            Assert.Equal("EC", jwk.GetProperty("kty").GetString());
            Assert.Equal("P-384", jwk.GetProperty("crv").GetString());

            using var key = ECDsa.Create(new ECParameters
            {
                Curve = ECCurve.NamedCurves.nistP384,
                Q = new ECPoint
                {
                    X = Base64Url.DecodeFromChars(jwk.GetProperty("x").GetString()!),
                    Y = Base64Url.DecodeFromChars(jwk.GetProperty("y").GetString()!)
                }
            });

            var signingInput = Encoding.ASCII.GetBytes($"{message.GetProperty("protected").GetString()}.{message.GetProperty("payload").GetString()}");
            var signature = Base64Url.DecodeFromChars(message.GetProperty("signature").GetString()!);
            Assert.Equal(96, signature.Length);
            return key.VerifyData(signingInput, signature, HashAlgorithmName.SHA384, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK);
            response.Headers.Add("Replay-Nonce", Base64Url.EncodeToString(Guid.NewGuid().ToByteArray()));

            switch (request.RequestUri!.AbsolutePath)
            {
                case "/directory":
                    response.Content = JsonContent.Create(new
                    {
                        newNonce = "https://acme.example/nonce",
                        newAccount = "https://acme.example/register",
                        keyChange = SupportsRollover ? "https://acme.example/change" : null,
                        newOrder = "https://acme.example/order"
                    });
                    break;
                case "/change":
                {
                    var outer = await request.Content!.ReadFromJsonAsync<JsonElement>(cancellationToken);
                    using var inner = JsonDocument.Parse(Base64Url.DecodeFromChars(outer.GetProperty("payload").GetString()!));
                    using var next = JsonDocument.Parse(Base64Url.DecodeFromChars(inner.RootElement.GetProperty("protected").GetString()!));
                    var jwk = next.RootElement.GetProperty("jwk");
                    Assert.True(VerifyEs384Signature(inner.RootElement, next.RootElement, jwk));
                    _candidate ??= jwk.GetRawText();
                    Assert.Equal(_candidate, jwk.GetRawText());
                    if (Interlocked.Increment(ref Changes) == 1 && Interrupt)
                    {
                        response.Dispose();
                        throw new HttpRequestException("Connection interrupted.");
                    }

                    response.Content = MalformedChange ? new StringContent("{") : JsonContent.Create(new { status = "valid" });
                    break;
                }
                case "/accounts/1":
                {
                    var signed = await request.Content!.ReadFromJsonAsync<JsonElement>(cancellationToken);
                    using var auth = JsonDocument.Parse(Base64Url.DecodeFromChars(signed.GetProperty("protected").GetString()!));
                    Assert.Equal("https://acme.example/accounts/1", auth.RootElement.GetProperty("kid").GetString());
                    if (auth.RootElement.GetProperty("alg").GetString() == "ES256")
                    {
                        LegacyChecks++;
                        if (Accepted)
                        {
                            response.StatusCode = HttpStatusCode.Forbidden;
                        }
                        response.Content = JsonContent.Create(new { status = "valid" });
                        break;
                    }

                    Assert.NotNull(_candidate);
                    using var candidate = JsonDocument.Parse(_candidate);
                    if (!VerifyEs384Signature(signed, auth.RootElement, candidate.RootElement))
                    {
                        response.StatusCode = HttpStatusCode.Forbidden;
                        response.Content = JsonContent.Create(new { type = "urn:ietf:params:acme:error:unauthorized" });
                        response.Content.Headers.ContentType = new("application/problem+json");
                        break;
                    }

                    response.Content = JsonContent.Create(new { status = "valid" });
                    break;
                }
                case "/register" when _candidate is not null:
                {
                    var query = await request.Content!.ReadFromJsonAsync<JsonElement>(cancellationToken);
                    using var lookup = JsonDocument.Parse(Base64Url.DecodeFromChars(query.GetProperty("payload").GetString()!));
                    Assert.True(lookup.RootElement.GetProperty("onlyReturnExisting").GetBoolean());
                    using var auth = JsonDocument.Parse(Base64Url.DecodeFromChars(query.GetProperty("protected").GetString()!));
                    Assert.Equal(_candidate, auth.RootElement.GetProperty("jwk").GetRawText());
                    Lookups++;
                    if (Accepted)
                    {
                        response.Headers.Location = LookupUrl;
                        response.Content = JsonContent.Create(new { status = "valid" });
                    }
                    else
                    {
                        response.StatusCode = HttpStatusCode.BadRequest;
                        response.Content = JsonContent.Create(new { type = "urn:ietf:params:acme:error:accountDoesNotExist" });
                        response.Content.Headers.ContentType = new("application/problem+json");
                    }

                    break;
                }
                case "/register":
                    var message = await request.Content!.ReadFromJsonAsync<JsonElement>(cancellationToken);
                    using (var header = JsonDocument.Parse(Base64Url.DecodeFromChars(message.GetProperty("protected").GetString()!)))
                    {
                        if (VerifyEs384Signatures)
                        {
                            Assert.True(VerifyEs384Signature(message, header.RootElement, header.RootElement.GetProperty("jwk")));
                        }

                        RegistrationKeys.Add(header.RootElement.GetProperty("jwk").GetRawText());
                    }

                    Interlocked.Increment(ref RegistrationCount);
                    Registering.TrySetResult();

                    if (PauseRegistration)
                    {
                        await Proceed.Task.WaitAsync(cancellationToken);
                    }

                    response.StatusCode = HttpStatusCode.Created;
                    response.Headers.Location = new Uri("https://acme.example/accounts/1");
                    response.Content = JsonContent.Create(new { status = "valid" });
                    break;
                case "/nonce":
                    break;
                default:
                    throw new InvalidOperationException($"Unexpected request: {request.RequestUri}");
            }

            return response;
        }
    }
}
