namespace Couchbox.Launcher.Network;

public enum RevertDecision
{
    /// <summary>Keep waiting; the person still has time.</summary>
    Wait,

    /// <summary>The person pressed "Keep these settings": the new settings stay.</summary>
    Keep,

    /// <summary>Time is up and nobody kept them: put the previous settings back.</summary>
    Revert,
}

/// <summary>
/// The rule for a Manual change on trial. The person has <see cref="Window"/> to press
/// "Keep these settings". If they have not by then, the previous settings come back, whether or not
/// the new ones seem to work (a wrong DNS server must not be kept silently either). The privileged
/// service asks this on a timer, so it does not depend on the browser page being alive.
/// </summary>
public static class RevertPolicy
{
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(60);

    public static RevertDecision Decide(bool confirmed, TimeSpan elapsed)
    {
        if (confirmed)
        {
            return RevertDecision.Keep;
        }

        return elapsed < Window ? RevertDecision.Wait : RevertDecision.Revert;
    }

    public static int SecondsLeft(TimeSpan elapsed) =>
        (int)Math.Max(0, Math.Ceiling((Window - elapsed).TotalSeconds));
}
