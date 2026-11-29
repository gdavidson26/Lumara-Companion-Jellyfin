// Lumara Companion for Jellyfin
// Copyright (C) 2026 Lumara
// Licensed under the GNU General Public License v3.0 (see LICENSE).

using System;
using System.IO;
using System.Linq;
using Jellyfin.Plugin.LumaraCompanion.Server;
using Jellyfin.Plugin.LumaraCompanion.UserData;
using Xunit;

namespace Jellyfin.Plugin.LumaraCompanion.Tests;

public class HouseholdTests
{
    private static readonly Guid Viewer = Guid.NewGuid();
    private static readonly Guid Ana = Guid.NewGuid();
    private static readonly Guid Ben = Guid.NewGuid();
    private static readonly Guid Cy = Guid.NewGuid();
    private static readonly Guid Film = Guid.NewGuid();
    private static readonly Guid Episode = Guid.NewGuid();
    private static readonly Guid Show = Guid.NewGuid();
    private static readonly Guid AdultFilm = Guid.NewGuid();
    private static readonly DateTime T0 = new(2026, 11, 23, 20, 0, 0, DateTimeKind.Utc);

    private static HouseholdTitle? Title(Guid id) =>
        id == Film ? new HouseholdTitle("Echo", null, null, "Movie", 54_000_000_000)
        : id == Episode ? new HouseholdTitle("Pilot", "Lumen Street", Show, "Episode", 30_000_000_000)
        : null; // AdultFilm: the viewer may not see it.

    [Fact]
    public void LeavesOutTheViewerOptOutsAndHiddenTitles()
    {
        var sessions = new[]
        {
            new PlayingSession(Viewer, "Me", Film, false, 1, T0),
            new PlayingSession(Ana, "Ana", Episode, true, 10, T0),
            new PlayingSession(Ben, "ben", Film, false, 20, T0),
            new PlayingSession(Cy, "Cy", AdultFilm, false, 30, T0),
            new PlayingSession(Guid.NewGuid(), "Private", Film, false, 40, T0),
        };
        var privateUser = sessions[4].UserId;
        var list = HouseholdRules.Select(Viewer, sessions, id => id != privateUser, Title);

        Assert.Equal(new[] { "Ana", "ben" }, list.Select(e => e.UserName));
        var ana = list[0];
        Assert.Equal("Lumen Street", ana.SeriesName);
        Assert.Equal(Show.ToString("N"), ana.SeriesId);
        Assert.True(ana.Paused);
        Assert.Equal(Episode.ToString("N"), ana.ItemId);
    }

    [Fact]
    public void OnePersonShowsOnceWithTheirNewestSession()
    {
        var sessions = new[]
        {
            new PlayingSession(Ana, "Ana", Film, false, 5, T0),
            new PlayingSession(Ana, "Ana", Episode, false, 6, T0.AddMinutes(3)),
            new PlayingSession(Guid.Empty, "Nobody", Film, false, 7, T0),
        };
        var entry = Assert.Single(HouseholdRules.Select(Viewer, sessions, _ => true, Title));
        Assert.Equal("Pilot", entry.Name);
    }

    [Fact]
    public void SharingIsOnUntilSomeoneTurnsItOff()
    {
        var dir = Path.Combine(Path.GetTempPath(), "lumara-household-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new UserJsonStore<HouseholdPrefs>(dir);
            Assert.True(store.Read(Ana).Share);
            store.Update(Ana, p =>
            {
                p.Share = false;
                return true;
            });
            Assert.False(store.Read(Ana).Share);
            Assert.True(store.Read(Ben).Share);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
