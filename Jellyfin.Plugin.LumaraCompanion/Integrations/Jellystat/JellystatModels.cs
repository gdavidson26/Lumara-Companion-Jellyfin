// Lumara Companion for Jellyfin
// Copyright (C) 2026 Lumara
// Licensed under the GNU General Public License v3.0 (see LICENSE).

using System;
using System.Collections.Generic;

namespace Jellyfin.Plugin.LumaraCompanion.Integrations.Jellystat;

/// <summary>Something playing right now, as the statistics need it.</summary>
/// <param name="SessionId">Jellyfin session id.</param>
/// <param name="UserId">Who is watching.</param>
/// <param name="TitleId">The film, or the show an episode belongs to.</param>
public sealed record WatchedNow(string SessionId, Guid UserId, Guid TitleId);

/// <summary>Plays and time watched in some period.</summary>
/// <param name="Plays">Number of plays.</param>
/// <param name="Seconds">Time watched.</param>
public sealed record WatchTotals(long Plays, long Seconds);

/// <summary>One finished or stopped play from Jellystat's history.</summary>
/// <param name="Name">Film or episode title.</param>
/// <param name="SeriesName">The show, for an episode.</param>
/// <param name="Season">Season number.</param>
/// <param name="Episode">Episode number.</param>
/// <param name="UserName">Who watched.</param>
/// <param name="Date">When, ISO 8601 UTC (empty when unknown).</param>
/// <param name="Seconds">Time watched.</param>
public sealed record RecentPlay(string Name, string? SeriesName, int? Season, int? Episode, string UserName, string Date, long Seconds);

/// <summary>What Jellystat knows about a person.</summary>
/// <param name="Day">The last 24 hours.</param>
/// <param name="Week">The last 7 days.</param>
/// <param name="Month">The last 30 days.</param>
/// <param name="Last">What they watched before this.</param>
public sealed record PersonStats(WatchTotals Day, WatchTotals Week, WatchTotals Month, RecentPlay? Last);

/// <summary>What Jellystat knows about a film or show.</summary>
/// <param name="All">Every play so far.</param>
/// <param name="Viewers">Who has watched it, most recent first.</param>
/// <param name="Last">The most recent play.</param>
public sealed record TitleStats(WatchTotals All, IReadOnlyList<string> Viewers, RecentPlay? Last);

/// <summary>The statistics for one session.</summary>
/// <param name="SessionId">Jellyfin session id.</param>
/// <param name="Person">About the viewer, when known.</param>
/// <param name="Title">About the title, when known.</param>
public sealed record SessionStats(string SessionId, PersonStats? Person, TitleStats? Title);

/// <summary>Answer of <c>GET /Lumara/Jellystat/NowPlaying</c>.</summary>
/// <param name="Linked">Jellystat is set up in the plugin.</param>
/// <param name="Reachable">It answered.</param>
/// <param name="Sessions">One entry per session that's playing something.</param>
public sealed record JellystatNow(bool Linked, bool Reachable, IReadOnlyList<SessionStats> Sessions);

/// <summary>A film, show or artist and how much it was played.</summary>
/// <param name="Id">Jellyfin item id.</param>
/// <param name="Name">Title.</param>
/// <param name="Plays">Plays.</param>
/// <param name="Seconds">Time watched.</param>
public sealed record RankedItem(string Id, string Name, long Plays, long Seconds);

/// <summary>One day's viewing.</summary>
/// <param name="Date">The day, "2026-12-30".</param>
/// <param name="Plays">Plays.</param>
/// <param name="Minutes">Time watched.</param>
public sealed record DayTotal(string Date, long Plays, long Minutes);

/// <summary>How plays reached people.</summary>
/// <param name="Direct">Played as they are.</param>
/// <param name="Remuxed">Repackaged without converting.</param>
/// <param name="Converted">Converted by the server.</param>
public sealed record MethodTotals(long Direct, long Remuxed, long Converted);

/// <summary>Answer of <c>GET /Lumara/Jellystat/Overview</c>.</summary>
/// <param name="Linked">Jellystat is set up in the plugin.</param>
/// <param name="Reachable">It answered.</param>
/// <param name="Days">Period length.</param>
/// <param name="Daily">Each day, oldest first.</param>
/// <param name="Methods">How plays reached people.</param>
/// <param name="Movies">Most played films.</param>
/// <param name="Series">Most played shows.</param>
/// <param name="Music">Most played music.</param>
/// <param name="People">Most active people.</param>
/// <param name="Apps">Most used apps.</param>
public sealed record JellystatOverview(
    bool Linked,
    bool Reachable,
    int Days,
    IReadOnlyList<DayTotal> Daily,
    MethodTotals Methods,
    IReadOnlyList<RankedItem> Movies,
    IReadOnlyList<RankedItem> Series,
    IReadOnlyList<RankedItem> Music,
    IReadOnlyList<RankedItem> People,
    IReadOnlyList<RankedItem> Apps);
