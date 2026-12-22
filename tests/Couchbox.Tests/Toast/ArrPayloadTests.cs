using System.Text.Json;
using Couchbox.Launcher.Toast;
using Xunit;

namespace Couchbox.Tests.Toast;

/// <summary>Radarr, Sonarr and Lidarr webhook bodies (fixtures shaped like the real ones) and what we make of them.</summary>
public class ArrPayloadTests
{
    private static ArrParse Parse(string json, ToastSource hint = ToastSource.Other) => ArrPayloads.Parse(JsonDocument.Parse(json).RootElement, hint);

    public const string RadarrImport = """
        {"eventType":"Download","isUpgrade":false,"instanceName":"Radarr",
         "movie":{"id":12,"title":"Alien","year":1979,"tmdbId":348,"folderPath":"/movies/Alien (1979)"},
         "remoteMovie":{"tmdbId":348,"title":"Alien","year":1979},
         "movieFile":{"id":3,"relativePath":"Alien.mkv","quality":"Bluray-1080p","size":123}}
        """;

    public const string SonarrOne = """
        {"eventType":"Download","isUpgrade":false,
         "series":{"id":1,"title":"Severance","year":2022},
         "episodes":[{"id":101,"episodeNumber":5,"seasonNumber":1,"title":"The You You Are"}],
         "episodeFile":{"id":9,"quality":"WEBDL-1080p"}}
        """;

    [Fact]
    public void Radarr_new_movie()
    {
        var p = Parse(RadarrImport);
        Assert.Equal(ArrOutcome.Item, p.Outcome);
        Assert.Equal(ToastSource.Radarr, p.Source);
        Assert.Equal("New Movie: Alien (1979)", p.Request!.Message);
        Assert.Equal("Radarr", p.Request.Title);
        Assert.Equal(ToastKind.NewItem, p.Request.Kind);
    }

    [Fact]
    public void Radarr_upgrade_says_upgraded_with_the_quality()
    {
        var p = Parse(RadarrImport.Replace("\"isUpgrade\":false", "\"isUpgrade\":true"));
        Assert.Equal("Upgraded: Alien (1979) (Bluray-1080p)", p.Request!.Message);
        Assert.Equal(ToastKind.Upgrade, p.Request.Kind);
    }

    [Fact]
    public void Quality_may_be_an_object_with_a_name()
    {
        var p = Parse("""{"eventType":"Download","isUpgrade":true,"movie":{"title":"Heat","year":1995},"movieFile":{"quality":{"quality":{"name":"WEBDL-2160p"}}}}""");
        Assert.Equal("Upgraded: Heat (1995) (WEBDL-2160p)", p.Request!.Message);
    }

    [Fact]
    public void Radarr_without_a_year_is_just_the_title()
    {
        Assert.Equal("New Movie: Heat", Parse("""{"eventType":"Download","movie":{"title":"Heat"}}""").Request!.Message);
    }

    [Fact]
    public void Sonarr_single_episode()
    {
        var p = Parse(SonarrOne);
        Assert.Equal(ToastSource.Sonarr, p.Source);
        Assert.Equal("New Episode: Severance S01E05 – The You You Are", p.Request!.Message);
        Assert.Equal(1, p.Request.Count);
    }

    [Fact]
    public void Sonarr_a_few_consecutive_episodes_become_a_range()
    {
        var p = Parse("""{"eventType":"Download","series":{"title":"Severance"},"episodes":[{"id":1,"seasonNumber":1,"episodeNumber":5},{"id":2,"seasonNumber":1,"episodeNumber":6},{"id":3,"seasonNumber":1,"episodeNumber":7}]}""");
        Assert.Equal("New Episodes: Severance S01E05-E07", p.Request!.Message);
        Assert.Equal(3, p.Request.Count);
    }

    [Fact]
    public void Sonarr_gappy_episodes_are_listed()
    {
        var p = Parse("""{"eventType":"Download","series":{"title":"Severance"},"episodes":[{"seasonNumber":1,"episodeNumber":5},{"seasonNumber":1,"episodeNumber":7}]}""");
        Assert.Equal("New Episodes: Severance S01E05, E07", p.Request!.Message);
    }

    [Fact]
    public void Sonarr_a_season_pack_is_one_season_message()
    {
        var eps = string.Join(",", Enumerable.Range(1, 10).Select(i => $"{{\"id\":{i},\"seasonNumber\":2,\"episodeNumber\":{i}}}"));
        var p = Parse($$"""{"eventType":"Download","series":{"title":"Severance"},"episodes":[{{eps}}]}""");
        Assert.Equal("New Season: Severance Season 2", p.Request!.Message);
        Assert.Equal(10, p.Request.Count);
    }

    [Fact]
    public void Sonarr_episodes_from_several_seasons_are_counted()
    {
        var p = Parse("""{"eventType":"Download","series":{"title":"Severance"},"episodes":[{"seasonNumber":1,"episodeNumber":9},{"seasonNumber":2,"episodeNumber":1}]}""");
        Assert.Equal("New Episodes: Severance (2 episodes)", p.Request!.Message);
    }

    [Fact]
    public void Sonarr_upgrade()
    {
        var p = Parse(SonarrOne.Replace("\"isUpgrade\":false", "\"isUpgrade\":true"));
        Assert.Equal("Upgraded: Severance S01E05 – The You You Are (WEBDL-1080p)", p.Request!.Message);
    }

    [Fact]
    public void Sonarr_v4_import_complete_is_news_too()
    {
        var p = Parse("""{"eventType":"ImportComplete","series":{"title":"Severance"},"episodes":[{"id":1,"seasonNumber":1,"episodeNumber":1},{"id":2,"seasonNumber":1,"episodeNumber":2}]}""");
        Assert.Equal(ArrOutcome.Item, p.Outcome);
        Assert.Equal("New Episodes: Severance S01E01-E02", p.Request!.Message);
    }

    [Fact]
    public void Lidarr_new_album()
    {
        var p = Parse("""{"eventType":"Download","isUpgrade":false,"artist":{"id":4,"artistName":"Radiohead"},"albums":[{"id":9,"title":"OK Computer"}],"trackFiles":[{"quality":"FLAC"}]}""");
        Assert.Equal(ToastSource.Lidarr, p.Source);
        Assert.Equal("New Album: Radiohead – OK Computer", p.Request!.Message);
    }

    [Fact]
    public void Lidarr_upgrade_and_the_older_event_name()
    {
        var p = Parse("""{"eventType":"AlbumDownload","isUpgrade":true,"artist":{"artistName":"Radiohead"},"albums":[{"title":"OK Computer"}],"trackFiles":[{"quality":"FLAC"}]}""");
        Assert.Equal("Upgraded: Radiohead – OK Computer (FLAC)", p.Request!.Message);
    }

    [Fact]
    public void Lidarr_several_albums()
    {
        var p = Parse("""{"eventType":"Download","artist":{"artistName":"Radiohead"},"albums":[{"title":"A"},{"title":"B"},{"title":"C"}]}""");
        Assert.Equal("New Albums: Radiohead (3 albums)", p.Request!.Message);
        Assert.Equal(3, p.Request.Count);
    }

    [Theory]
    [InlineData("""{"eventType":"Test","movie":{"title":"Test Title"}}""", "Radarr")]
    [InlineData("""{"eventType":"Test","series":{"title":"Test Title"},"episodes":[{"title":"Test"}]}""", "Sonarr")]
    [InlineData("""{"eventType":"Test","artist":{"artistName":"Test Artist"},"albums":[{"title":"Test Album"}]}""", "Lidarr")]
    public void Test_events_say_the_app_can_reach_couchbox(string json, string app)
    {
        var p = Parse(json);
        Assert.Equal(ArrOutcome.Test, p.Outcome);
        Assert.Equal(app + " can reach Couchbox", p.Request!.Message);
        Assert.Equal(ToastKind.Test, p.Request.Kind);
    }

    [Fact]
    public void A_test_with_no_movie_or_series_uses_the_address_hint()
    {
        Assert.Equal("Sonarr can reach Couchbox", Parse("""{"eventType":"Test"}""", ToastSource.Sonarr).Request!.Message);
        Assert.Equal(ArrOutcome.Test, Parse("""{"eventType":"Test"}""").Outcome);
    }

    [Theory]
    [InlineData("""{"eventType":"Health","level":"warning","message":"Indexers unavailable","type":"IndexerStatusCheck"}""")]
    [InlineData("""{"eventType":"HealthRestored","previousMessage":"x"}""")]
    [InlineData("""{"eventType":"ApplicationUpdate","message":"Updated to 5"}""")]
    [InlineData("""{"eventType":"Rename","movie":{"title":"Alien"}}""")]
    [InlineData("""{"eventType":"Grab","movie":{"title":"Alien","year":1979}}""")]
    [InlineData("""{"eventType":"MovieDelete","movie":{"title":"Alien"}}""")]
    [InlineData("""{"eventType":"EpisodeFileDelete","series":{"title":"S"},"episodes":[{"seasonNumber":1,"episodeNumber":1}]}""")]
    [InlineData("""{"eventType":"SeriesAdd","series":{"title":"S"}}""")]
    [InlineData("""{"eventType":"Retag","artist":{"artistName":"A"}}""")]
    [InlineData("""{"eventType":"ManualInteractionRequired","movie":{"title":"A"}}""")]
    public void Noise_is_acknowledged_and_never_shown(string json)
    {
        var p = Parse(json);
        Assert.NotEqual(ArrOutcome.Item, p.Outcome);
        Assert.Null(p.Request);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"eventType":"Download"}""")]
    [InlineData("""{"eventType":"Download","movie":{}}""")]
    [InlineData("""{"eventType":"Download","series":{"title":null},"episodes":"nope"}""")]
    [InlineData("""{"eventType":5,"movie":7}""")]
    [InlineData("[]")]
    [InlineData("\"text\"")]
    public void Odd_bodies_never_throw_and_show_nothing(string json)
    {
        var p = Parse(json);
        Assert.Null(p.Request);
    }

    [Fact]
    public void Episodes_with_missing_numbers_and_titles_still_make_a_message()
    {
        var p = Parse("""{"eventType":"Download","series":{"title":"Show"},"episodes":[{}]}""");
        Assert.Equal("New Episode: Show S00E00", p.Request!.Message);
    }

    [Fact]
    public void The_same_episode_twice_has_the_same_dedupe_key_so_arr_retries_show_once()
    {
        var a = Parse(SonarrOne).Request!;
        var b = Parse(SonarrOne).Request!;
        Assert.Equal(a.Key, b.Key);
        Assert.NotEqual(a.Key, Parse(SonarrOne.Replace("\"id\":101", "\"id\":102")).Request!.Key);
        Assert.NotEqual(Parse(RadarrImport).Request!.Key, Parse(RadarrImport.Replace("\"isUpgrade\":false", "\"isUpgrade\":true")).Request!.Key);
    }

    [Fact]
    public void Long_titles_are_capped_at_160_characters()
    {
        var p = Parse("{\"eventType\":\"Download\",\"movie\":{\"title\":\"" + new string('A', 400) + "\"}}");
        Assert.True(p.Request!.Message.Length <= 160);
    }
}
