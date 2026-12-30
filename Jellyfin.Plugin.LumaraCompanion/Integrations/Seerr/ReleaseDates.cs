// Lumara Companion for Jellyfin
// Copyright (C) 2026 Lumara
// Licensed under the GNU General Public License v3.0 (see LICENSE).

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.LumaraCompanion.Configuration;

namespace Jellyfin.Plugin.LumaraCompanion.Integrations.Seerr;

/// <summary>When a requested title comes out, or came out.</summary>
/// <param name="Date">"yyyy-MM-dd", or ISO 8601 UTC when the time is known (episodes).</param>
/// <param name="Kind">
/// "cinema", "digital", "disc" (only when no digital date is known), "episode"
/// (the next one) or "release" (nobody says which kind).
/// </param>
public sealed record ReleaseDate(string Date, string Kind);

/// <summary>
/// Finds the release dates shown under a request: when a film is in cinemas and
/// when it comes out digitally, or a show's next episode.
/// </summary>
/// <remarks>
/// Radarr and Sonarr are asked first: they're what will fetch the title, and
/// they keep the digital and disc dates Seerr's own summary leaves out. The
/// details Seerr already sent (TMDB's dates) fill in what they don't know, and
/// everything for a request that waits for approval, which isn't in either yet.
/// Endpoints: Radarr <c>/api/v3/movie?tmdbId=</c> (<c>digitalRelease</c>,
/// <c>physicalRelease</c>, <c>inCinemas</c>), Sonarr <c>/api/v3/series?tvdbId=</c>
/// (<c>nextAiring</c>, also per season under <c>statistics</c>).
/// </remarks>
public sealed class ReleaseDates
{
    // Dates move rarely, and an open Requests screen refreshes often.
    private static readonly TimeSpan CacheFor = TimeSpan.FromHours(1);

    // Without an answer, look again sooner: the title may just have been added.
    private static readonly TimeSpan MissFor = TimeSpan.FromMinutes(2);

    // The list may not wait long for an app that is down.
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(4);
    private const int MaxCached = 2000;

    private readonly ServiceClient _client;
    private readonly Func<DateTime> _clock;
    private readonly ConcurrentDictionary<string, (DateTime At, IReadOnlyList<ReleaseDate> Found)> _cache = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="ReleaseDates"/> class.
    /// </summary>
    /// <param name="client">Calls Radarr and Sonarr with the stored keys.</param>
    /// <param name="clock">Current time (UTC).</param>
    public ReleaseDates(ServiceClient client, Func<DateTime> clock)
    {
        _client = client;
        _clock = clock;
    }

    /// <summary>
    /// The dates for a title.
    /// </summary>
    /// <param name="mediaType">"movie" or "tv".</param>
    /// <param name="tmdbId">TMDB id (Radarr's key).</param>
    /// <param name="tvdbId">TheTVDB id (Sonarr's key), when known.</param>
    /// <param name="seasons">Requested seasons; empty for all.</param>
    /// <param name="seerrDetails">Seerr's details of the title (JSON), when at hand.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The dates in the order to show them; empty when nobody knows one.</returns>
    public async Task<IReadOnlyList<ReleaseDate>> FindAsync(string mediaType, long tmdbId, long? tvdbId, IReadOnlyList<int> seasons, string? seerrDetails, CancellationToken cancellationToken)
    {
        var key = string.Create(
            CultureInfo.InvariantCulture,
            $"{_client.Integrations.Revision}:{mediaType}:{tmdbId}:{tvdbId}:{string.Join(',', seasons)}");
        IReadOnlyList<ReleaseDate> found;
        if (_cache.TryGetValue(key, out var hit) && _clock() - hit.At < (hit.Found.Count == 0 ? MissFor : CacheFor))
        {
            found = hit.Found;
        }
        else
        {
            found = await AskAsync(mediaType, tmdbId, tvdbId, seasons, cancellationToken).ConfigureAwait(false);
            if (_cache.Count >= MaxCached)
            {
                _cache.Clear();
            }

            _cache[key] = (_clock(), found);
        }

        if (seerrDetails is null)
        {
            return Pick(found, []);
        }

        using var doc = JsonDocument.Parse(seerrDetails);
        return Pick(found, FromSeerr(doc.RootElement, mediaType, seasons, _clock()));
    }

    /// <summary>
    /// What to show: the first source's dates, with the second filling the gaps.
    /// </summary>
    /// <param name="first">Radarr's or Sonarr's dates.</param>
    /// <param name="second">Seerr's dates.</param>
    /// <returns>One date of each kind, cinema first.</returns>
    public static IReadOnlyList<ReleaseDate> Pick(IReadOnlyList<ReleaseDate> first, IReadOnlyList<ReleaseDate> second)
    {
        var all = first.Concat(second).DistinctBy(d => d.Kind).ToList();
        if (all.Any(d => d.Kind == "digital"))
        {
            // The disc usually follows the digital copy; two dates say enough.
            all.RemoveAll(d => d.Kind == "disc");
        }

        if (all.Any(d => d.Kind != "release"))
        {
            all.RemoveAll(d => d.Kind == "release");
        }

        return all.OrderBy(d => d.Kind == "cinema" ? 0 : 1).ToList();
    }

    /// <summary>
    /// A film's dates from Radarr.
    /// </summary>
    /// <param name="movie">Radarr's film.</param>
    /// <returns>The dates it has.</returns>
    public static IReadOnlyList<ReleaseDate> FromRadarr(JsonElement movie) =>
        Days((movie.Date("inCinemas"), "cinema"), (movie.Date("digitalRelease"), "digital"), (movie.Date("physicalRelease"), "disc"));

    /// <summary>
    /// A show's next episode from Sonarr, within the requested seasons.
    /// </summary>
    /// <param name="series">Sonarr's show.</param>
    /// <param name="seasons">Requested seasons; empty for all.</param>
    /// <returns>The date; empty when nothing is scheduled.</returns>
    public static IReadOnlyList<ReleaseDate> FromSonarr(JsonElement series, IReadOnlyList<int> seasons)
    {
        var next = seasons.Count == 0
            ? series.Date("nextAiring")
            : series.Arr("seasons")
                .Where(s => s.Int("seasonNumber") is { } n && seasons.Contains(n))
                .Select(s => s.Get("statistics").Date("nextAiring"))
                .Aggregate((DateTime?)null, Earliest);
        return next is { } when ? [new ReleaseDate(Json.Iso(when), "episode")] : [];
    }

    /// <summary>
    /// The dates from Seerr's details, which carry TMDB's.
    /// </summary>
    /// <param name="root">Details root (/api/v1/movie/{id} or /tv/{id}).</param>
    /// <param name="mediaType">"movie" or "tv".</param>
    /// <param name="seasons">Requested seasons; empty for all.</param>
    /// <param name="now">Current time (UTC).</param>
    /// <returns>The dates it has.</returns>
    public static IReadOnlyList<ReleaseDate> FromSeerr(JsonElement root, string mediaType, IReadOnlyList<int> seasons, DateTime now)
    {
        if (mediaType != "tv")
        {
            // TMDB's release types: 2 cinema (limited), 3 cinema, 4 digital,
            // 5 physical. Countries differ by months; the American date is the
            // one these copies appear by.
            var countries = root.Get("releases").Arr("results").ToList();
            var american = countries.Where(c => c.Str("iso_3166_1") == "US").ToList();
            DateTime? Of(params long[] types) => First(american, types) ?? First(countries, types);
            return Days((Of(3) ?? Of(2), "cinema"), (Of(4), "digital"), (Of(5), "disc"), (root.Date("releaseDate"), "release"));
        }

        var next = root.Get("nextEpisodeToAir");
        if (next.Date("airDate") is { } airs && (seasons.Count == 0 || (next.Int("seasonNumber") is { } n && seasons.Contains(n))))
        {
            return Days((airs, "episode"));
        }

        // The first requested season that is still to come, or else the newest.
        var starts = root.Arr("seasons")
            .Where(s => s.Int("seasonNumber") is { } number && (seasons.Count == 0 ? number > 0 : seasons.Contains(number)))
            .Select(s => s.Date("airDate"))
            .OfType<DateTime>()
            .Order()
            .ToList();
        var coming = starts.Where(d => d >= now.Date).ToList();
        return Days((coming.Count > 0 ? coming[0] : starts.Count > 0 ? starts[^1] : root.Date("firstAirDate"), "release"));
    }

    private static DateTime? First(IEnumerable<JsonElement> countries, long[] types) =>
        countries
            .SelectMany(c => c.Arr("release_dates"))
            .Where(r => r.Long("type") is { } type && types.Contains(type))
            .Select(r => r.Date("release_date"))
            .Aggregate((DateTime?)null, Earliest);

    private static DateTime? Earliest(DateTime? a, DateTime? b) => a is null ? b : b is null || a <= b ? a : b;

    private static List<ReleaseDate> Days(params (DateTime? When, string Kind)[] dates) =>
        dates
            .Where(d => d.When is not null)
            .Select(d => new ReleaseDate(d.When!.Value.ToUniversalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), d.Kind))
            .ToList();

    private async Task<IReadOnlyList<ReleaseDate>> AskAsync(string mediaType, long tmdbId, long? tvdbId, IReadOnlyList<int> seasons, CancellationToken cancellationToken)
    {
        var tv = mediaType == "tv";
        if (tv && tvdbId is null or <= 0)
        {
            return [];
        }

        using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        patience.CancelAfter(Patience);
        try
        {
            var response = tv
                ? await _client.SendAsync(IntegrationKind.Sonarr, HttpMethod.Get, string.Create(CultureInfo.InvariantCulture, $"/api/v3/series?tvdbId={tvdbId}"), null, patience.Token).ConfigureAwait(false)
                : await _client.SendAsync(IntegrationKind.Radarr, HttpMethod.Get, string.Create(CultureInfo.InvariantCulture, $"/api/v3/movie?tmdbId={tmdbId}"), null, patience.Token).ConfigureAwait(false);
            using var doc = response.Json();
            if (doc is null)
            {
                return [];
            }

            // An app that doesn't know the filter answers with everything it has.
            var title = doc.RootElement.Arr().FirstOrDefault(t => tv ? t.Long("tvdbId") == tvdbId : t.Long("tmdbId") == tmdbId);
            return title.ValueKind != JsonValueKind.Object ? [] : tv ? FromSonarr(title, seasons) : FromRadarr(title);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return [];
        }
    }
}
