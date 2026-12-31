// Lumara Companion for Jellyfin
// Copyright (C) 2026 Lumara
// Licensed under the GNU General Public License v3.0 (see LICENSE).

using System.Linq;
using System.Text.Json;
using Jellyfin.Plugin.LumaraCompanion.Integrations.Jellystat;
using Xunit;

namespace Jellyfin.Plugin.LumaraCompanion.Tests;

public class JellystatTests
{
    private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement;

    [Fact]
    public void TotalsReadNumbersSentAsText()
    {
        Assert.Equal(new WatchTotals(12, 45_678), JellystatService.Totals(Parse("""{"Plays":"12","total_playback_duration":"45678.4","UserId":"a","Name":"Ana"}""")));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("""{"Plays":"0","total_playback_duration":null}""")]
    [InlineData("""{"Plays":-4,"total_playback_duration":-9}""")]
    public void NothingWatchedIsZero(string json)
    {
        Assert.Equal(new WatchTotals(0, 0), JellystatService.Totals(Parse(json)));
    }

    [Fact]
    public void HistoryKeepsWhatThePageShowsAndDropsTheAddress()
    {
        var plays = JellystatService.History(Parse("""
            {"current_page":1,"pages":1,"size":2,"results":[
              {"NowPlayingItemName":"Half Loop","SeriesName":"Lumen Street","SeasonNumber":1,"EpisodeNumber":2,"UserName":"Ana","PlaybackDuration":"1800","ActivityDateInserted":"2026-12-30T20:15:00.000Z","RemoteEndPoint":"192.0.2.7"},
              {"NowPlayingItemName":"Echo","SeriesName":null,"UserName":"Ben","PlaybackDuration":60,"ActivityDateInserted":null},
              {"NowPlayingItemName":null,"UserName":"Cy"}]}
            """));

        Assert.Equal(2, plays.Count);
        Assert.Equal(new RecentPlay("Half Loop", "Lumen Street", 1, 2, "Ana", "2026-12-30T20:15:00Z", 1800), plays[0]);
        Assert.Equal(new RecentPlay("Echo", null, null, null, "Ben", string.Empty, 60), plays[1]);
        Assert.DoesNotContain("192.0.2.7", JsonSerializer.Serialize(plays), System.StringComparison.Ordinal);
    }

    [Fact]
    public void RankedListsTakeTitlesPeopleAndApps()
    {
        var titles = JellystatService.Ranked(Parse("""[{"Plays":"9","total_playback_duration":"100","Name":"Echo","Id":"abc"},{"Plays":"0","Name":"Never","Id":"d"},{"Plays":"3","Name":null}]"""));
        Assert.Equal(new RankedItem("abc", "Echo", 9, 100), Assert.Single(titles));

        var people = JellystatService.Ranked(Parse("""[{"Plays":"5","UserId":"u1","Name":"Ana"}]"""));
        Assert.Equal(new RankedItem("u1", "Ana", 5, 0), Assert.Single(people));

        var apps = JellystatService.Ranked(Parse("""[{"Plays":"5","Client":"Lumara"}]"""));
        Assert.Equal("Lumara", Assert.Single(apps).Name);

        Assert.Empty(JellystatService.Ranked(Parse("""{"error":"x"}""")));
    }

    [Fact]
    public void MethodsAreAddedUpByKind()
    {
        var m = JellystatService.Methods(Parse("""[{"Name":"DirectPlay","Count":"70"},{"Name":"Transcode","Count":"12"},{"Name":"Transcode (Audio)","Count":3},{"Name":"DirectStream","Count":"5"},{"Name":null,"Count":"4"}]"""));
        Assert.Equal(new MethodTotals(70, 5, 15), m);
    }

    [Fact]
    public void DaysAddTheLibrariesUpOldestFirst()
    {
        var days = JellystatService.Daily(
            Parse("""
                {"libraries":[{"Id":"1","Name":"Films"}],"stats":[
                  {"Key":"Dec 30, 2026","Films":{"count":2,"duration":190},"Shows":{"count":"3","duration":"95"}},
                  {"Key":"Dec 29, 2026","Films":{"count":0,"duration":0}},
                  {"Key":"Dec 28, 2026","Films":{"count":1,"duration":10}},
                  {"Key":"odd","Films":{"count":9,"duration":9}}]}
                """),
            2);
        Assert.Equal(new[] { new DayTotal("2026-12-29", 0, 0), new DayTotal("2026-12-30", 5, 285) }, days.ToArray());
    }
}
