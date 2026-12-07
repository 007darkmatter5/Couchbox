using Xunit;
using Couchbox.Launcher.Web;

namespace Couchbox.Tests;

public sealed class FixedHostName(string name) : IHostNameSource
{
    public string Current() => name;
}

public class HostNameTests
{
    [Theory]
    [InlineData("s \"couchbox8\"\n", "couchbox8")]
    [InlineData("s \"Couchbox\"", "couchbox")]
    [InlineData("s \"my-box-2\"", "my-box-2")]
    [InlineData("", null)]
    [InlineData(null, null)]
    [InlineData("s \"\"", null)]
    [InlineData("garbage", null)]
    [InlineData("Failed to get property LLMNRHostname", null)]
    [InlineData("s \"a b\"", null)]
    [InlineData("s \"a.b\"", null)]
    [InlineData("s \"-x\"", null)]
    [InlineData("s \"x<script>\"", null)]
    [InlineData("s \"a\\\"b\"", null)]
    public void The_parser_is_strict(string? text, string? expected) => Assert.Equal(expected, HostNameSource.Parse(text));

    [Fact]
    public void A_label_longer_than_63_is_refused()
    {
        Assert.Equal(new string('a', 63), HostNameSource.Parse("s \"" + new string('a', 63) + "\""));
        Assert.Null(HostNameSource.Parse("s \"" + new string('a', 64) + "\""));
    }

    [Fact]
    public void Failures_fall_back_and_the_answer_is_cached_for_a_while()
    {
        var time = new WebTestClock(new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));
        var calls = 0;
        var src = new HostNameSource(() => { calls++; return calls == 1 ? "s \"couchbox8\"" : throw new InvalidOperationException(); }, time);
        Assert.Equal("couchbox8", src.Current());
        time.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal("couchbox8", src.Current());
        Assert.Equal(1, calls);
        time.Advance(TimeSpan.FromSeconds(25));
        Assert.Equal("couchbox", src.Current());
        Assert.Equal(2, calls);
    }
}
