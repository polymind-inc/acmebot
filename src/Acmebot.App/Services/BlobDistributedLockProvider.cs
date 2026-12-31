using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Azure.Storage.Blobs.Specialized;

using Microsoft.Extensions.Logging;

namespace Acmebot.App.Services;

internal sealed class BlobDistributedLockProvider(
    BlobContainerClient containerClient,
    ILogger<BlobDistributedLockProvider> logger,
    TimeProvider? timeProvider = null) : IDistributedLockProvider
{
    private readonly TimeProvider _clock = timeProvider ?? TimeProvider.System;

    public async Task<IDistributedLock> AcquireAsync(string name, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        await containerClient.CreateIfNotExistsAsync(cancellationToken: cancellationToken);

        var lockBlob = containerClient.GetBlobClient($"locks/{name}");

        try
        {
            await lockBlob.UploadAsync(BinaryData.FromString(string.Empty), overwrite: false, cancellationToken);
        }
        catch (RequestFailedException ex) when (ex.ErrorCode == BlobErrorCode.BlobAlreadyExists ||
                                                ex.ErrorCode == BlobErrorCode.LeaseIdMissing)
        {
            // Another worker already created the lock blob. Never overwrite or delete it.
        }

        var leaseClient = lockBlob.GetBlobLeaseClient();

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                var startedAt = _clock.GetTimestamp();
                await leaseClient.AcquireAsync(BlobDistributedLock.LeaseDuration, cancellationToken: cancellationToken);

                // Reserve enough time for the first renewal and its timeout, even if the response was delayed.
                if (_clock.GetElapsedTime(startedAt) >= BlobDistributedLock.AcquisitionBudget)
                {
                    await BlobDistributedLock.ReleaseLeaseAsync(leaseClient);
                    throw new TimeoutException("The Blob lease acquisition response arrived too late to safely start work.");
                }

                return new BlobDistributedLock(leaseClient, logger, cancellationToken, timeProvider: _clock, leaseStartedAt: startedAt);
            }
            catch (RequestFailedException ex) when (ex.ErrorCode == BlobErrorCode.LeaseAlreadyPresent ||
                                                    ex.ErrorCode == BlobErrorCode.LeaseIsBreakingAndCannotBeAcquired)
            {
                await Task.Delay(Random.Shared.Next(250, 750), cancellationToken);
            }
        }
    }
}
