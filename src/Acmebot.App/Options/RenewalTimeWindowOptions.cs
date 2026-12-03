namespace Acmebot.App.Options;

/// <summary>
/// Daily UTC time window for automatic renewals. May cross midnight (e.g. 22:00-02:00).
/// </summary>
public class RenewalTimeWindowOptions
{
    public TimeSpan Start { get; set; }

    public TimeSpan End { get; set; }

    public bool IsValid() => IsTimeOfDay(Start) && IsTimeOfDay(End) && Start != End;

    private static bool IsTimeOfDay(TimeSpan value) => value >= TimeSpan.Zero && value < TimeSpan.FromDays(1);

    public override string ToString() => $"{Start:hh\\:mm}-{End:hh\\:mm} UTC";
}
