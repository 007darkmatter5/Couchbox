using System.Text.RegularExpressions;
using Xunit;

namespace Couchbox.Tests;

/// <summary>0.6.25 fix: a string component parameter written as Note="_model.X" (no @) passes the literal text.</summary>
public class RazorStringParamTests
{
    [Fact]
    public void No_razor_string_parameter_is_a_bare_member_reference()
    {
        var src = Path.Combine(CollectorHarness.RepoRoot(), "src");
        var bad = new List<string>();
        foreach (var f in Directory.EnumerateFiles(src, "*.razor", SearchOption.AllDirectories))
            foreach (Match m in Regex.Matches(File.ReadAllText(f), @"\b(?:Note|Heading)=""_[^""]*"""))
                bad.Add($"{Path.GetFileName(f)}: {m.Value}");
        Assert.True(bad.Count == 0, "missing @ on string parameter: " + string.Join("; ", bad));
    }
}
