namespace Couchbox.Games;

/// <summary>Shares the box can offer on the setup screen. A list file is enough when discovery is quiet.</summary>
public static class ShareFinder
{
    public static IReadOnlyList<string> Read(string? listPath)
    {
        var found = new List<string>();
        if (!string.IsNullOrEmpty(listPath) && File.Exists(listPath))
        {
            foreach (var line in File.ReadAllLines(listPath))
            {
                var unc = line.Trim().Replace('\\', '/');
                if (ShareMount.IsUnc(unc) && !found.Contains(unc, StringComparer.OrdinalIgnoreCase))
                {
                    found.Add(unc);
                }
            }
        }

        return found;
    }
}
