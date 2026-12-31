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

namespace Jellyfin.Plugin.LumaraCompanion.Integrations.Jellystat;

/// <summary>
/// Viewing statistics from Jellystat for the Server screen's Now playing page.
/// </summary>
/// <remarks>
/// Endpoints and field names are from Jellystat 1.1 (github.com/CyferShepard/Jellystat,
/// backend/routes/stats.js and api.js). Its history also holds IP addresses and
/// device ids; those are left out here because the page has no use for them.
/// </remarks>
public sealed class JellystatService
{
    /// <summary>The periods the overview offers, in days.</summary>
    public static readonly IReadOnlyList<int> Periods = [7, 30, 90];

    /// <summary>More sessions than this at once get no statistics (each costs a few requests).</summary>
    private const int MaxSessions = 24;

    private const int DayHours = 24;

    /// <summary>Long enough to mean "ever": 20 years.</summary>
    private const int EverHours = 20 * 365 * DayHours;

    // The page asks every few seconds while someone watches; Jellystat only
    // learns something new when a play ends.
    private static readonly TimeSpan SessionFor = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan OverviewFor = TimeSpan.FromMinutes(5);

    // A Jellystat that doesn't answer costs a full time limit per question, so
    // it's left alone for a while.
    private static readonly TimeSpan DownFor = TimeSpan.FromSeconds(45);

    private readonly ServiceClient _client;
    private readonly ConcurrentDictionary<string, (DateTime Until, object Value)> _cache = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="JellystatService"/> class.
    /// </summary>
    /// <param name="client">Service client.</param>
    public JellystatService(ServiceClient client)
    {
        _client = client;
    }

    private bool Linked => _client.Integrations.IsConfigured(IntegrationKind.Jellystat);

    private string DownKey => Key("down", string.Empty);

    /// <summary>Statistics for what's playing now.</summary>
    /// <param name="sessions">The sessions that are playing something.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>One entry per session.</returns>
    public async Task<JellystatNow> NowPlayingAsync(IReadOnlyList<WatchedNow> sessions, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        if (!Linked)
        {
            return new JellystatNow(false, false, []);
        }

        if (Fresh<object>(DownKey) is not null)
        {
            return new JellystatNow(true, false, []);
        }

        var stats = await Task.WhenAll(sessions.Take(MaxSessions).Select(async s =>
        {
            var person = PersonAsync(s.UserId, cancellationToken);
            var title = TitleAsync(s.TitleId, cancellationToken);
            return new SessionStats(s.SessionId, await person.ConfigureAwait(false), await title.ConfigureAwait(false));
        })).ConfigureAwait(false);
        return new JellystatNow(true, Fresh<object>(DownKey) is null, stats);
    }

    /// <summary>The server's viewing over a period.</summary>
    /// <param name="days">Period, one of <see cref="Periods"/> (anything else means 30).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The overview.</returns>
    public async Task<JellystatOverview> OverviewAsync(int days, CancellationToken cancellationToken)
    {
        days = Periods.Contains(days) ? days : 30;
        var none = new JellystatOverview(Linked, false, days, [], new MethodTotals(0, 0, 0), [], [], [], [], []);
        if (!Linked || Fresh<object>(DownKey) is not null)
        {
            return none;
        }

        var key = Key("overview", days.ToString(CultureInfo.InvariantCulture));
        if (Fresh<JellystatOverview>(key) is { } known)
        {
            return known;
        }

        var daily = Ask(HttpMethod.Get, "/stats/getViewsOverTime?days=" + days.ToString(CultureInfo.InvariantCulture), null, r => Daily(r, days), cancellationToken);
        var methods = Ask(HttpMethod.Post, "/stats/getPlaybackMethodStats", new { days }, Methods, cancellationToken);
        var movies = Ask(HttpMethod.Post, "/stats/getMostViewedByType", new { days, type = "Movie" }, Ranked, cancellationToken);
        var series = Ask(HttpMethod.Post, "/stats/getMostViewedByType", new { days, type = "Series" }, Ranked, cancellationToken);
        var music = Ask(HttpMethod.Post, "/stats/getMostViewedByType", new { days, type = "Audio" }, Ranked, cancellationToken);
        var apps = Ask(HttpMethod.Post, "/stats/getMostUsedClient", new { days }, Ranked, cancellationToken);
        var people = await Ask(HttpMethod.Post, "/stats/getMostActiveUsers", new { days }, Ranked, cancellationToken).ConfigureAwait(false) ?? [];
        // That list only counts plays; the time comes from each person's totals.
        var timed = await Task.WhenAll(people.Select(async p =>
            p with { Seconds = (await TotalsAsync("/stats/getGlobalUserStats", new { hours = days * DayHours, userid = p.Id }, cancellationToken).ConfigureAwait(false))?.Seconds ?? 0 })).ConfigureAwait(false);

        var overview = new JellystatOverview(
            true,
            true,
            days,
            await daily.ConfigureAwait(false) ?? [],
            await methods.ConfigureAwait(false) ?? new MethodTotals(0, 0, 0),
            await movies.ConfigureAwait(false) ?? [],
            await series.ConfigureAwait(false) ?? [],
            await music.ConfigureAwait(false) ?? [],
            timed,
            await apps.ConfigureAwait(false) ?? []);
        if (Fresh<object>(DownKey) is not null)
        {
            return none;
        }

        return Keep(key, OverviewFor, overview);
    }

    /// <summary>Reads <c>{Plays, total_playback_duration}</c>. The numbers arrive as text.</summary>
    /// <param name="root">The answer.</param>
    /// <returns>The totals (zeros when it's empty).</returns>
    internal static WatchTotals Totals(JsonElement root) =>
        new(Math.Max(0, root.Long("Plays") ?? 0), Seconds(root, "total_playback_duration"));

    /// <summary>Reads a page of history, newest first.</summary>
    /// <param name="root">The answer of <c>getUserHistory</c> or <c>getItemHistory</c>.</param>
    /// <returns>The plays.</returns>
    internal static IReadOnlyList<RecentPlay> History(JsonElement root) =>
        root.Arr("results")
            .Select(r => new RecentPlay(
                r.Str("NowPlayingItemName") ?? string.Empty,
                string.IsNullOrEmpty(r.Str("SeriesName")) ? null : r.Str("SeriesName"),
                r.Int("SeasonNumber"),
                r.Int("EpisodeNumber"),
                r.Str("UserName") ?? string.Empty,
                r.Date("ActivityDateInserted") is { } at ? Json.Iso(at) : string.Empty,
                Seconds(r, "PlaybackDuration")))
            .Where(p => p.Name.Length > 0)
            .ToList();

    /// <summary>Reads a most-played list of titles, people or apps.</summary>
    /// <param name="root">The answer.</param>
    /// <returns>Up to five entries.</returns>
    internal static IReadOnlyList<RankedItem> Ranked(JsonElement root) =>
        root.Arr()
            .Select(r => new RankedItem(
                r.Str("Id") ?? r.Str("UserId") ?? string.Empty,
                r.Str("Name") ?? r.Str("Client") ?? string.Empty,
                r.Long("Plays") ?? 0,
                Seconds(r, "total_playback_duration")))
            .Where(p => p.Name.Length > 0 && p.Plays > 0)
            .Take(5)
            .ToList();

    /// <summary>Adds up <c>[{Name, Count}]</c> by how each play reached the person.</summary>
    /// <param name="root">The answer.</param>
    /// <returns>The totals.</returns>
    internal static MethodTotals Methods(JsonElement root)
    {
        long direct = 0, remuxed = 0, converted = 0;
        foreach (var row in root.Arr())
        {
            var name = row.Str("Name") ?? string.Empty;
            var count = Math.Max(0, row.Long("Count") ?? 0);
            if (name.StartsWith("DirectPlay", StringComparison.OrdinalIgnoreCase))
            {
                direct += count;
            }
            else if (name.StartsWith("DirectStream", StringComparison.OrdinalIgnoreCase))
            {
                remuxed += count;
            }
            else if (name.StartsWith("Transcode", StringComparison.OrdinalIgnoreCase))
            {
                converted += count;
            }
        }

        return new MethodTotals(direct, remuxed, converted);
    }

    /// <summary>
    /// Adds up the libraries of each day in <c>{stats: [{Key: "Dec 30, 2026", Films: {count, duration}}]}</c>.
    /// </summary>
    /// <param name="root">The answer.</param>
    /// <param name="days">How many days to keep (it sends one more).</param>
    /// <returns>Each day, oldest first.</returns>
    internal static IReadOnlyList<DayTotal> Daily(JsonElement root, int days) =>
        root.Arr("stats")
            .Select(row =>
            {
                if (!DateTime.TryParse(row.Str("Key"), CultureInfo.GetCultureInfo("en-US"), DateTimeStyles.None, out var day))
                {
                    return null;
                }

                long plays = 0, minutes = 0;
                foreach (var library in row.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.Object))
                {
                    plays += library.Value.Long("count") ?? 0;
                    minutes += library.Value.Long("duration") ?? 0;
                }

                return new DayTotal(day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), plays, minutes);
            })
            .OfType<DayTotal>()
            .OrderBy(d => d.Date, StringComparer.Ordinal)
            .TakeLast(days)
            .ToList();

    // A sum over nothing is null, and a sum of decimals can carry a fraction.
    private static long Seconds(JsonElement e, string name) => (long)Math.Clamp(e.Num(name) ?? 0, 0, long.MaxValue / 2);

    private async Task<PersonStats?> PersonAsync(Guid user, CancellationToken cancellationToken)
    {
        var id = user.ToString("N");
        var key = Key("person", id);
        if (Fresh<PersonStats>(key) is { } known)
        {
            return known;
        }

        Task<WatchTotals?> Over(int hours) => TotalsAsync("/stats/getGlobalUserStats", new { hours, userid = id }, cancellationToken);
        var day = Over(DayHours);
        var week = Over(7 * DayHours);
        var month = Over(30 * DayHours);
        var last = Ask(HttpMethod.Post, "/api/getUserHistory?size=1&page=1", new { userid = id }, History, cancellationToken);
        if (await month.ConfigureAwait(false) is not { } m)
        {
            return null;
        }

        var none = new WatchTotals(0, 0);
        var before = await last.ConfigureAwait(false) ?? [];
        return Keep(key, SessionFor, new PersonStats(await day.ConfigureAwait(false) ?? none, await week.ConfigureAwait(false) ?? none, m, before.Count > 0 ? before[0] : null));
    }

    private async Task<TitleStats?> TitleAsync(Guid title, CancellationToken cancellationToken)
    {
        var id = title.ToString("N");
        var key = Key("title", id);
        if (Fresh<TitleStats>(key) is { } known)
        {
            return known;
        }

        var history = Ask(HttpMethod.Post, "/api/getItemHistory?size=100&page=1", new { itemid = id }, History, cancellationToken);
        if (await TotalsAsync("/stats/getGlobalItemStats", new { hours = EverHours, itemid = id }, cancellationToken).ConfigureAwait(false) is not { } all)
        {
            return null;
        }

        var plays = await history.ConfigureAwait(false) ?? [];
        var viewers = plays.Select(p => p.UserName).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return Keep(key, SessionFor, new TitleStats(all, viewers, plays.Count > 0 ? plays[0] : null));
    }

    private async Task<WatchTotals?> TotalsAsync(string path, object body, CancellationToken cancellationToken) =>
        await Ask(HttpMethod.Post, path, body, Totals, cancellationToken).ConfigureAwait(false);

    // One question. Null when it wasn't answered; no answer at all (as opposed
    // to an error for this one question) also rests Jellystat for a while.
    private async Task<T?> Ask<T>(HttpMethod method, string path, object? body, Func<JsonElement, T> read, CancellationToken cancellationToken)
        where T : class
    {
        var response = await _client.SendAsync(IntegrationKind.Jellystat, method, path, body is null ? null : JsonSerializer.Serialize(body), cancellationToken).ConfigureAwait(false);
        if (response.Status is ServiceResponse.Unreachable or ServiceResponse.TimedOut or 401 or 403 && !cancellationToken.IsCancellationRequested)
        {
            Keep(DownKey, DownFor, new object());
        }

        using var doc = response.Json();
        return doc is null ? null : read(doc.RootElement);
    }

    // The settings revision is part of every key, so a new address or key
    // doesn't keep showing answers from the old one.
    private string Key(string kind, string id) => string.Create(CultureInfo.InvariantCulture, $"{_client.Integrations.Revision}:{kind}:{id}");

    private T? Fresh<T>(string key)
        where T : class
        => _cache.TryGetValue(key, out var e) && e.Until > DateTime.UtcNow ? e.Value as T : null;

    private T Keep<T>(string key, TimeSpan time, T value)
        where T : class
    {
        var now = DateTime.UtcNow;
        foreach (var old in _cache.Where(e => e.Value.Until <= now).Select(e => e.Key).ToList())
        {
            _cache.TryRemove(old, out _);
        }

        _cache[key] = (now + time, value);
        return value;
    }
}
