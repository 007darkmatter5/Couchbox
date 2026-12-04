namespace Couchbox.Launcher.Network;

public static class SignalBars
{
    /// <summary>
    /// iwd reports signal in hundredths of a dBm (-4500 is -45 dBm). 4 bars is strong, 1 is weak.
    /// </summary>
    public static int FromIwd(int hundredthsDbm)
    {
        var dbm = hundredthsDbm / 100.0;
        return dbm >= -55 ? 4 : dbm >= -65 ? 3 : dbm >= -75 ? 2 : 1;
    }

    public static string Label(int bars) => bars switch
    {
        >= 4 => "Strong",
        3 => "Good",
        2 => "Fair",
        _ => "Weak",
    };

    /// <summary>Four glyphs; filled ones are lit.</summary>
    public static string Glyphs(int bars)
    {
        bars = Math.Clamp(bars, 0, 4);
        return new string('▮', bars) + new string('▯', 4 - bars);
    }
}
