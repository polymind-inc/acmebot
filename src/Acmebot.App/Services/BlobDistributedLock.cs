using Azure;
using Azure.Storage.Blobs.Specialized;

using Microsoft.Extensions.Logging;

namespace Acmebot.App.Services;

internal sealed partial class BlobDistributedLock : IDistributedLock
{
    internal static readonly TimeSpan LeaseDuration = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan s_renewalInterval = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan s_renewalTimeout = TimeSpan.FromSeconds(20);
    internal static TimeSpan AcquisitionBudget => LeaseDuration - s_renewalInterval - s_renewalTimeout;

    private readonly BlobLeaseClient _leaseClient;
    private readonly ILogger _logger;
    private readonly TimeProvider _timeProvider;
    private readonly CancellationTokenSource _operationCancellation;
    private readonly CancellationTokenSource _renewalCancellation = new();
    private readonly Task _renewalTask;
    private readonly Lock _renewalGate = new();
    private RenewalAttempt? _activeRenewal;
    private bool _disposed;

    public BlobDistributedLock(BlobLeaseClient leaseClient, ILogger logger, CancellationToken cancellationToken,
        TimeSpan? renewalInterval = null, TimeProvider? timeProvider = null, long? leaseStartedAt = null)
    {
        _leaseClient = leaseClient;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _operationCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _renewalTask = RenewAsync(renewalInterval ?? s_renewalInterval, leaseStartedAt ?? _timeProvider.GetTimestamp());
    }

    public CancellationToken CancellationToken => _operationCancellation.Token;

    public async ValueTask DisposeAsync()
    {
        lock (_renewalGate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (_activeRenewal is { } renewal)
            {
                renewal.Outcome.TrySetResult(HasRenewalTimedOut(renewal)
                    ? RenewalOutcome.TimedOut : RenewalOutcome.Disposed);
            }
        }

        using var operationCancellation = _operationCancellation;
        using var renewalCancellation = _renewalCancellation;
        Exception? renewalFailure = null;

        try
        {
            await AwaitBothAsync(renewalCancellation.CancelAsync(), _renewalTask);
        }
        catch (Exception ex)
        {
            renewalFailure = ex;
            throw;
        }
        finally
        {
            try
            {
                await ReleaseLeaseAsync(_leaseClient);
            }
            catch (Exception releaseFailure) when (renewalFailure is not null)
            {
                throw new AggregateException(renewalFailure, releaseFailure);
            }
        }
    }

    internal static async Task ReleaseLeaseAsync(BlobLeaseClient leaseClient)
    {
        try
        {
            // Cleanup must still run when the caller or lease-loss token has been cancelled.
            using var releaseTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await leaseClient.ReleaseAsync(cancellationToken: releaseTimeout.Token);
        }
        catch (Exception ex) when (ex is RequestFailedException or OperationCanceledException)
        {
            // The finite lease expires after a worker crash or an unsuccessful release.
        }
        catch (AggregateException ex) when (IsExpectedRetryFailure(ex))
        {
            // The Azure retry policy can aggregate failures from multiple attempts.
        }
    }

    private async Task RenewAsync(TimeSpan renewalInterval, long leaseStartedAt)
    {
        var disposalToken = _renewalCancellation.Token;

        try
        {
            using var timer = new PeriodicTimer(renewalInterval, _timeProvider);

            while (true)
            {
                var remaining = LeaseDuration - _timeProvider.GetElapsedTime(leaseStartedAt);
                if (remaining <= TimeSpan.Zero)
                {
                    break;
                }

                try
                {
                    await timer.WaitForNextTickAsync(disposalToken).AsTask().WaitAsync(remaining, _timeProvider);
                }
                catch (TimeoutException)
                {
                    break;
                }

                var startedAt = _timeProvider.GetTimestamp();
                remaining = LeaseDuration - _timeProvider.GetElapsedTime(leaseStartedAt, startedAt);
                if (remaining <= TimeSpan.Zero)
                {
                    break;
                }

                var timeout = remaining < s_renewalTimeout ? remaining : s_renewalTimeout;
                if (!await RenewLeaseAsync(startedAt, timeout))
                {
                    return;
                }

                // Azure can renew as soon as the request is sent. Response latency consumes lease time.
                leaseStartedAt = startedAt;
            }

            await LogRenewalFailureAsync(new TimeoutException("The Blob lease expired before renewal could start."),
                _operationCancellation.CancelAsync());
        }
        catch (OperationCanceledException ex) when (ex.CancellationToken == disposalToken && disposalToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception renewalFailure)
        {
            try
            {
                await _operationCancellation.CancelAsync();
            }
            catch (AggregateException cancellationFailure)
            {
                throw new AggregateException(renewalFailure, cancellationFailure);
            }

            throw;
        }
    }

    private async Task<bool> RenewLeaseAsync(long startedAt, TimeSpan timeoutDuration)
    {
        using var timeout = new CancellationTokenSource(timeoutDuration, _timeProvider);
        using var requestCancellation = new CancellationTokenSource();
        // The first outcome is final. Later responses or cancellation signals cannot replace it.
        var attempt = new RenewalAttempt(timeout.Token, startedAt, timeoutDuration);
        using var timeoutRegistration = attempt.TimeoutToken.Register(() =>
        {
            lock (_renewalGate)
            {
                attempt.Outcome.TrySetResult(RenewalOutcome.TimedOut);
            }
        });
        lock (_renewalGate)
        {
            if (_disposed)
            {
                return false;
            }

            _activeRenewal = attempt;
        }

        var requestToken = requestCancellation.Token;

        try
        {
            var renewal = SendRenewalAsync(requestToken, attempt);
            var result = await attempt.Outcome.Task;
            if (result == RenewalOutcome.Completed)
            {
                return await ObserveRenewalAsync(renewal);
            }

            if (result == RenewalOutcome.Disposed)
            {
                await AwaitBothAsync(requestCancellation.CancelAsync(), ObserveRenewalAsync(renewal, disposalRequestToken: requestToken));
                return false;
            }

            // Stop protected work at the deadline, even if Azure later returns a successful response.
            var operationStopped = _operationCancellation.CancelAsync();
            var requestStopped = AwaitBothAsync(requestCancellation.CancelAsync(), ObserveRenewalAsync(renewal, timedOut: true));
            await LogRenewalFailureAsync(new TimeoutException("The distributed lock blob lease renewal timed out."),
                AwaitBothAsync(operationStopped, requestStopped));
            return false;
        }
        finally
        {
            lock (_renewalGate)
            {
                _activeRenewal = null;
            }
        }
    }

    // The deadline can elapse before its timer callback acquires the renewal gate.
    private bool HasRenewalTimedOut(RenewalAttempt attempt)
        => attempt.TimeoutToken.IsCancellationRequested || _timeProvider.GetElapsedTime(attempt.StartedAt) >= attempt.Timeout;

    private async Task SendRenewalAsync(CancellationToken requestToken, RenewalAttempt attempt)
    {
        try
        {
            await _leaseClient.RenewAsync(cancellationToken: requestToken);
        }
        finally
        {
            lock (_renewalGate)
            {
                attempt.Outcome.TrySetResult(HasRenewalTimedOut(attempt) ? RenewalOutcome.TimedOut : RenewalOutcome.Completed);
            }
        }
    }

    private async Task<bool> ObserveRenewalAsync(Task renewal, CancellationToken disposalRequestToken = default, bool timedOut = false)
    {
        try
        {
            await renewal;
            return true;
        }
        catch (Exception ex) when (ex is RequestFailedException or OperationCanceledException ||
                                   ex is AggregateException retryFailure && IsExpectedRetryFailure(retryFailure))
        {
            if (!timedOut && !(disposalRequestToken.CanBeCanceled && IsRequestCancellation(ex, disposalRequestToken)))
            {
                var operationStopped = _operationCancellation.CancelAsync();
                await LogRenewalFailureAsync(ex, operationStopped);
            }

            return false;
        }
    }

    private async Task LogRenewalFailureAsync(Exception failure, Task stopped)
    {
        Exception? loggingFailure = null;

        try
        {
            LogLeaseRenewalFailed(_logger, failure);
        }
        catch (Exception ex)
        {
            loggingFailure = ex;
            throw;
        }
        finally
        {
            try
            {
                await stopped;
            }
            catch (Exception cleanupFailure) when (loggingFailure is not null)
            {
                throw new AggregateException(loggingFailure, cleanupFailure);
            }
        }
    }

    private static bool IsRequestCancellation(Exception exception, CancellationToken requestToken)
    {
        if (exception is AggregateException retryFailure && IsExpectedRetryFailure(retryFailure))
        {
            exception = retryFailure.InnerExceptions[^1];
        }

        return exception is OperationCanceledException cancelled && cancelled.CancellationToken == requestToken;
    }

    private static async Task AwaitBothAsync(Task first, Task second)
    {
        var completion = Task.WhenAll(first, second);
        try
        {
            await completion;
        }
        catch (Exception) when (completion.Exception is { InnerExceptions.Count: > 1 } failures)
        {
            throw failures;
        }
    }

    private static bool IsExpectedRetryFailure(AggregateException exception)
        => exception.InnerExceptions.Count > 0 && exception.InnerExceptions.All(failure => failure is RequestFailedException or OperationCanceledException);

    private enum RenewalOutcome
    {
        Completed,
        Disposed,
        TimedOut
    }

    private sealed class RenewalAttempt(CancellationToken timeoutToken, long startedAt, TimeSpan timeout)
    {
        public CancellationToken TimeoutToken { get; } = timeoutToken;
        public long StartedAt { get; } = startedAt;
        public TimeSpan Timeout { get; } = timeout;
        public TaskCompletionSource<RenewalOutcome> Outcome { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    [LoggerMessage(LogLevel.Warning, "Failed to renew the distributed lock blob lease. Cancelling the protected operation.")]
    private static partial void LogLeaseRenewalFailed(ILogger logger, Exception exception);
}
