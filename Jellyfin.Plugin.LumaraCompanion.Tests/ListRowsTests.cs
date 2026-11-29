// Lumara Companion for Jellyfin
// Copyright (C) 2026 Lumara
// Licensed under the GNU General Public License v3.0 (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.LumaraCompanion.Integrations;
using Xunit;

namespace Jellyfin.Plugin.LumaraCompanion.Tests;

public class ListRowsTests
{
    [Theory]
    [InlineData("https://mdblist.com/lists/garycrawfordgc/latest-tv-shows", IntegrationKind.MdbList, "/lists/garycrawfordgc/latest-tv-shows/items")]
    [InlineData("mdblist.com/lists/linaspurinis/top-watched-movies-of-the-week/", IntegrationKind.MdbList, "/lists/linaspurinis/top-watched-movies-of-the-week/items")]
    [InlineData("https://mdblist.com/lists/14", IntegrationKind.MdbList, "/lists/14/items")]
    [InlineData("https://www.themoviedb.org/list/8136-best-picture", IntegrationKind.Tmdb, "/list/8136")]
    [InlineData("https://themoviedb.org/list/28", IntegrationKind.Tmdb, "/list/28")]
    [InlineData("  8136 ", IntegrationKind.Tmdb, "/list/8136")]
    public void KnownLinksParse(string link, IntegrationKind kind, string path)
    {
        var s = ListRowsService.Parse(link);
        Assert.NotNull(s);
        Assert.Equal(kind, s!.Kind);
        Assert.Equal(path, s.Path);
    }

    [Theory]
    [InlineData("")]
    [InlineData("https://example.com/lists/a/b")]
    [InlineData("https://mdblist.com/lists/a/b/../../admin")]
    [InlineData("https://mdblist.com/lists/a%2F..%2Fx/b")]
    [InlineData("https://mdblist.com/lists/user/list?apikey=x")]
    [InlineData("ftp://mdblist.com/lists/a/b")]
    [InlineData("https://www.themoviedb.org/movie/603")]
    [InlineData("https://mdblist.com.evil.test/lists/a/b")]
    public void OtherLinksAreRefused(string link)
    {
        var s = ListRowsService.Parse(link);
        // A query string is ignored rather than passed on; everything else is refused.
        Assert.True(s is null || !s.Path.Contains('?', StringComparison.Ordinal));
        if (!link.Contains("?apikey", StringComparison.Ordinal))
        {
            Assert.Null(s);
        }
    }

    [Fact]
    public void RowsAreCheckedAndGetIds()
    {
        var rows = new List<ListRowSetting>
        {
            new() { Title = "  Oscar winners ", Link = "https://www.themoviedb.org/list/8136" },
            new() { Id = "0a1b2c3d", Title = "Trending", Link = "https://mdblist.com/lists/a/b" },
        };
        Assert.True(ListRowsService.Validate(rows, out _));
        Assert.Equal("Oscar winners", rows[0].Title);
        Assert.Matches("^[0-9a-f]{8}$", rows[0].Id);
        Assert.Equal("0a1b2c3d", rows[1].Id);

        Assert.False(ListRowsService.Validate([new() { Title = "", Link = "8136" }], out var e1));
        Assert.Contains("title", e1, StringComparison.Ordinal);
        Assert.False(ListRowsService.Validate([new() { Title = "X", Link = "https://example.com" }], out var e2));
        Assert.Contains("mdblist.com", e2, StringComparison.Ordinal);
        Assert.False(ListRowsService.Validate(Enumerable.Range(0, ListRowsService.MaxRows + 1).Select(_ => new ListRowSetting { Title = "X", Link = "1" }).ToList(), out _));
        Assert.False(ListRowsService.Validate([new() { Id = "aaaaaaaa", Title = "A", Link = "1" }, new() { Id = "aaaaaaaa", Title = "B", Link = "2" }], out _));
    }

    [Fact]
    public void MdbListItemsReadInRankOrder()
    {
        var entries = ListRowsService.ParseMdbList("""
        {"movies":[{"id":603,"rank":2,"imdb_id":"tt0133093","tvdb_id":null,"mediatype":"movie"}],
         "shows":[{"id":95396,"rank":1,"imdb_id":"tt11280740","tvdb_id":371980,"mediatype":"show"}],
         "pagination":{}}
        """);
        Assert.Equal(2, entries.Count);
        Assert.Equal(new ListEntry("tv", 95396, 371980, "tt11280740"), entries[0]);
        Assert.Equal(new ListEntry("movie", 603, null, "tt0133093"), entries[1]);
        Assert.Empty(ListRowsService.ParseMdbList("not json"));
    }

    [Fact]
    public void TmdbItemsKeepFilmsAndShows()
    {
        var (entries, pages) = ListRowsService.ParseTmdb("""
        {"name":"Best","items":[{"id":603,"media_type":"movie"},{"id":1396,"media_type":"tv"},{"id":5,"media_type":"person"}],"total_pages":3}
        """);
        Assert.Equal(3, pages);
        Assert.Equal(new[] { "movie", "tv" }, entries.Select(e => e.MediaType));
        Assert.Equal(1, ListRowsService.ParseTmdb("""{"items":[]}""").Pages);
    }

    [Fact]
    public void MatchKeepsOrderAndDropsMissesAndRepeats()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var entries = new[] { new ListEntry("movie", 1, null, null), new ListEntry("movie", 2, null, null), new ListEntry("movie", 3, null, null), new ListEntry("movie", 4, null, null) };
        var ids = ListRowsService.Match(entries, e => e.Tmdb switch { 1 => b, 3 => a, 4 => b, _ => null });
        Assert.Equal(new[] { b.ToString("N"), a.ToString("N") }, ids);
    }
}
