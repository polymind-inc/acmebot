using Acmebot.App.Acme;

using Xunit;

namespace Acmebot.App.Tests;

public sealed class FileSystemAcmeStateStoreTests
{
    [Fact]
    public async Task FileSystemStore_RequiresKnownStateFileNames()
    {
        var directory = Directory.CreateTempSubdirectory("acmebot-state-");
        try
        {
            var store = new FileSystemAcmeStateStore(Path.Join(directory.FullName, "state"));
            var cancellationToken = TestContext.Current.CancellationToken;
            var outsidePath = Path.Join(directory.FullName, "account.json");
            await File.WriteAllTextAsync(outsidePath, "\"outside\"", cancellationToken);

            await Assert.ThrowsAsync<ArgumentException>("path", () => store.LoadAsync<string>(outsidePath, cancellationToken));
            await Assert.ThrowsAsync<ArgumentException>("path", () => store.TryCreateAsync("new", "nested/account_key.json", cancellationToken));
            await Assert.ThrowsAsync<ArgumentException>("path", () => store.SaveAsync("updated", "../account.json", cancellationToken));
            await Assert.ThrowsAsync<ArgumentException>("path", () => store.SaveAsync("updated", "../STATE/account.json", cancellationToken));
            await Assert.ThrowsAsync<ArgumentException>("path", () => store.SaveAsync("updated", "account.lock", cancellationToken));
            Assert.Equal("\"outside\"", await File.ReadAllTextAsync(outsidePath, cancellationToken));

            await store.SaveAsync("inside", "account.json", cancellationToken);
            Assert.Equal("inside", await store.LoadAsync<string>("account.json", cancellationToken));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task FileSystemStore_WhenSerializationFails_RemovesTemporaryFileAndPreservesState()
    {
        var directory = Directory.CreateTempSubdirectory("acmebot-state-");
        try
        {
            var store = new FileSystemAcmeStateStore(directory.FullName);
            var cancellationToken = TestContext.Current.CancellationToken;
            await store.SaveAsync("existing", "account.json", cancellationToken);

            await Assert.ThrowsAsync<NotSupportedException>(() => store.SaveAsync(new { Type = typeof(string) }, "account.json", cancellationToken));

            Assert.Equal("existing", await store.LoadAsync<string>("account.json", cancellationToken));
            Assert.Empty(directory.EnumerateFiles("*.tmp"));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
