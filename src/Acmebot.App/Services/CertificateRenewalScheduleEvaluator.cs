using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Acmebot.App.Services;

internal static class CertificateRenewalScheduleEvaluator
{
    // RFC 9773 Section 4.3.2 requires reasonable limits on the renewalInfo checking interval.
    // The bounds follow the example given in the RFC: under one minute is treated as one
    // minute, over one day is treated as one day.
    private static readonly TimeSpan s_minCheckInterval = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan s_maxCheckInterval = TimeSpan.FromDays(1);

    public static bool ShouldRenew(
        DateTimeOffset? notBefore,
        DateTimeOffset? createdOn,
        DateTimeOffset? expiresOn,
        int renewBeforeExpiry,
        DateTimeOffset now)
    {
        if (expiresOn is not { } expires)
        {
            return false;
        }

        var effectiveNotBefore = notBefore ?? createdOn;

        if (expires <= now)
        {
            return true;
        }

        if (effectiveNotBefore is null || effectiveNotBefore.Value > expires)
        {
            return false;
        }

        var lifetime = expires - effectiveNotBefore.Value;
        var renewalThreshold = TimeSpan.FromTicks((long)(lifetime.Ticks * (renewBeforeExpiry / 100d)));
        var suggestedWindowStart = expires - renewalThreshold;

        return suggestedWindowStart <= now;
    }

    public static DateTimeOffset SelectRenewalTime(string certificateIdentifier, DateTimeOffset suggestedWindowStart, DateTimeOffset suggestedWindowEnd)
    {
        if (suggestedWindowEnd <= suggestedWindowStart)
        {
            throw new ArgumentException("The suggested renewal window end must be after its start.", nameof(suggestedWindowEnd));
        }

        // RFC 9773 Section 4.2 requires selecting a uniform random time within the suggested
        // window and renewing at exactly that moment. Deriving the offset from a hash of the
        // certificate identifier and the window keeps the selection stable across evaluations
        // without persisting state, while still spreading renewals across clients.
        var seed = SHA256.HashData(Encoding.UTF8.GetBytes($"{certificateIdentifier}|{suggestedWindowStart.UtcTicks}|{suggestedWindowEnd.UtcTicks}"));
        var windowTicks = (suggestedWindowEnd - suggestedWindowStart).Ticks;
        var offsetTicks = (long)(BinaryPrimitives.ReadUInt64LittleEndian(seed) % (ulong)windowTicks);

        return suggestedWindowStart.AddTicks(offsetTicks);
    }

    /// <summary>
    /// Selects a renewal time inside both the suggested window and the daily time window.
    /// Falls back to the normal selection if they do not overlap.
    /// </summary>
    public static DateTimeOffset SelectRenewalTime(
        string certificateIdentifier,
        DateTimeOffset suggestedWindowStart,
        DateTimeOffset suggestedWindowEnd,
        TimeSpan timeWindowStart,
        TimeSpan timeWindowEnd)
    {
        var renewalTime = SelectRenewalTime(certificateIdentifier, suggestedWindowStart, suggestedWindowEnd);

        var aligned = AlignToTimeWindow(renewalTime, timeWindowStart, timeWindowEnd);

        if (aligned < suggestedWindowEnd)
        {
            return aligned;
        }

        // Too late: take the first time window inside the suggested window.
        var earliest = IsWithinTimeWindow(suggestedWindowStart, timeWindowStart, timeWindowEnd)
            ? suggestedWindowStart
            : GetNextTimeWindowStart(suggestedWindowStart, timeWindowStart);

        return earliest < suggestedWindowEnd ? earliest : renewalTime;
    }

    public static bool IsWithinTimeWindow(DateTimeOffset time, TimeSpan timeWindowStart, TimeSpan timeWindowEnd)
    {
        var timeOfDay = time.UtcDateTime.TimeOfDay;

        return timeWindowStart < timeWindowEnd
            ? timeOfDay >= timeWindowStart && timeOfDay < timeWindowEnd
            : timeOfDay >= timeWindowStart || timeOfDay < timeWindowEnd;
    }

    public static DateTimeOffset GetNextTimeWindowStart(DateTimeOffset time, TimeSpan timeWindowStart)
    {
        var utc = time.ToUniversalTime();
        var candidate = new DateTimeOffset(utc.UtcDateTime.Date, TimeSpan.Zero).Add(timeWindowStart);

        return candidate > utc ? candidate : candidate.AddDays(1);
    }

    /// <summary>
    /// Moves a time outside the daily time window into the next window.
    /// The offset is derived from the input, so the result is stable and spread across the window.
    /// </summary>
    public static DateTimeOffset AlignToTimeWindow(DateTimeOffset time, TimeSpan timeWindowStart, TimeSpan timeWindowEnd)
    {
        if (IsWithinTimeWindow(time, timeWindowStart, timeWindowEnd))
        {
            return time;
        }

        var windowLength = timeWindowEnd > timeWindowStart
            ? timeWindowEnd - timeWindowStart
            : timeWindowEnd + TimeSpan.FromDays(1) - timeWindowStart;
        var offset = TimeSpan.FromTicks(time.UtcTicks % windowLength.Ticks);

        return GetNextTimeWindowStart(time, timeWindowStart).Add(offset);
    }

    public static DateTimeOffset SelectNextCheck(
        DateTimeOffset now,
        DateTimeOffset renewalTime,
        TimeSpan? retryAfter,
        TimeSpan renewalInfoCheckInterval)
    {
        var interval = ClampCheckInterval(retryAfter ?? renewalInfoCheckInterval);
        var nextRenewalInfoCheck = now.Add(interval);

        return renewalTime > now && renewalTime < nextRenewalInfoCheck ? renewalTime : nextRenewalInfoCheck;
    }

    private static TimeSpan ClampCheckInterval(TimeSpan interval)
    {
        if (interval < s_minCheckInterval)
        {
            return s_minCheckInterval;
        }

        return interval > s_maxCheckInterval ? s_maxCheckInterval : interval;
    }
}
