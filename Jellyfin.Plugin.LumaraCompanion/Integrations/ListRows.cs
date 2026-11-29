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
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.LumaraCompanion.Integrations;

/// <summary>An admin's Home row built from a public MDBList or TMDB list.</summary>
public sealed class ListRowSetting
{
    /// <summary>Gets or sets the row's id (8 hex characters, made by the plugin).</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Gets or sets the row title people see.</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>Gets or sets the list's address as the admin pasted it (an mdblist.com or themoviedb.org list link).</summary>
    public string Link { get; set; } = string.Empty;
}

/// <summary>A row as everyone may see it: no link, just the id and title.</summary>
/// <param name="Id">Row id.</param>
/// <param name="Title">Row title.</param>
public sealed record ListRowInfo(string Id, string Title);

/// <summary>Where a list lives, parsed from the admin's link.</summary>
/// <param name="Kind">MDBList or TMDB.</param>
/// <param name="Path">Validated API path for its items (no host, no key).</param>
public sealed record ListSource(IntegrationKind Kind, string Path);

/// <summary>One title on a list, by the ids the library can be matched on.</summary>
/// <param name="MediaType">"movie" or "tv".</param>
/// <param name="Tmdb">TMDB id.</param>
/// <param name="Tvdb">TheTVDB id.</param>
/// <param name="Imdb">IMDb id.</param>
public sealed record ListEntry(string MediaType, long? Tmdb, long? Tvdb, string? Imdb);

/// <summary>
/// Home rows from public MDBList and TMDB lists, set up by an admin. The plugin
/// fetches each list with the server's own keys (devices never contact MDBList
/// or TMDB), caches it for six hours, and answers each viewer with the titles
/// from their own library that they're allowed to see, in the list's order.
/// </summary>
/// <remarks>
/// MDBList (api.mdblist.com/docs, schema checked 2026-11-23):
/// <c>GET /lists/{user}/{slug}/items</c> or <c>/lists/{id}/items</c> with
/// <c>limit</c>/<c>offset</c> answers <c>{movies: [...], shows: [...]}</c>; each
/// entry has <c>id</c> (TMDB), <c>imdb_id</c> and <c>tvdb_id</c>. TMDB v3:
/// <c>GET /3/list/{id}?page=n</c> answers <c>items: [{id, media_type}]</c>.
/// </remarks>
public sealed partial class ListRowsService
{
    /// <summary>Most rows an admin can add.</summary>
    public const int MaxRows = 12;

    /// <summary>Longest row title.</summary>
    public const int MaxTitle = 60;

    /// <summary>Most titles read from one list.</summary>
    public const int MaxEntries = 200;

    /// <summary>Most titles in a row.</summary>
    public const int MaxShown = 60;

    private static readonly TimeSpan CacheFor = TimeSpan.FromHours(6);

    private readonly ServiceClient _client;
    private readonly LibraryIndex _index;
    private readonly Func<DateTime> _clock;
    private readonly ConcurrentDictionary<string, (DateTime At, IReadOnlyList<ListEntry> Entries)> _cache = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="ListRowsService"/> class.
    /// </summary>
    /// <param name="client">Calls MDBList and TMDB with the server's keys.</param>
    /// <param name="index">Matches list ids to library items.</param>
    /// <param name="clock">Current time (UTC), injectable for tests.</param>
    public ListRowsService(ServiceClient client, LibraryIndex index, Func<DateTime>? clock = null)
    {
        _client = client;
        _index = index;
        _clock = clock ?? (() => DateTime.UtcNow);
    }

    /// <summary>
    /// Reads an mdblist.com or themoviedb.org list link (or a bare TMDB list
    /// number). Only the expected shapes are accepted, and the API path is built
    /// from the parsed parts, so nothing the admin typed reaches a URL unchecked.
    /// </summary>
    /// <param name="link">What the admin pasted.</param>
    /// <returns>The source, or <c>null</c> when it isn't a list link Lumara knows.</returns>
    public static ListSource? Parse(string? link)
    {
        var text = (link ?? string.Empty).Trim();
        if (text.Length is 0 or > 300)
        {
            return null;
        }

        if (TmdbBare().Match(text) is { Success: true } bare)
        {
            return new ListSource(IntegrationKind.Tmdb, "/list/" + bare.Groups[1].Value);
        }

        if (!Uri.TryCreate(text.Contains("://", StringComparison.Ordinal) ? text : "https://" + text, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("https" or "http"))
        {
            return null;
        }

        var host = uri.Host.ToLowerInvariant();
        var path = uri.AbsolutePath.TrimEnd('/');
        if (host is "mdblist.com" or "www.mdblist.com")
        {
            if (MdbUserList().Match(path) is { Success: true } m)
            {
                return new ListSource(IntegrationKind.MdbList, $"/lists/{m.Groups[1].Value}/{m.Groups[2].Value}/items");
            }

            return MdbIdList().Match(path) is { Success: true } i
                ? new ListSource(IntegrationKind.MdbList, $"/lists/{i.Groups[1].Value}/items")
                : null;
        }

        if (host is "themoviedb.org" or "www.themoviedb.org" && TmdbList().Match(path) is { Success: true } t)
        {
            return new ListSource(IntegrationKind.Tmdb, "/list/" + t.Groups[1].Value);
        }

        return null;
    }

    /// <summary>
    /// Checks an admin's rows, trimming text and giving new rows an id.
    /// </summary>
    /// <param name="rows">The rows.</param>
    /// <param name="error">Plain-English reason when invalid.</param>
    /// <returns><c>true</c> if they can be saved.</returns>
    public static bool Validate(IList<ListRowSetting> rows, out string error)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count > MaxRows)
        {
            error = $"Up to {MaxRows} list rows.";
            return false;
        }

        foreach (var r in rows)
        {
            r.Title = (r.Title ?? string.Empty).Trim();
            r.Link = (r.Link ?? string.Empty).Trim();
            if (r.Title.Length is 0 or > MaxTitle)
            {
                error = $"Each row needs a title of up to {MaxTitle} characters.";
                return false;
            }

            if (Parse(r.Link) is null)
            {
                error = $"\"{r.Title}\": use a list link from mdblist.com or themoviedb.org.";
                return false;
            }

            if (!RowId().IsMatch(r.Id ?? string.Empty))
            {
                r.Id = Guid.NewGuid().ToString("N")[..8];
            }
        }

        if (rows.Select(r => r.Id).Distinct(StringComparer.Ordinal).Count() != rows.Count)
        {
            error = "Two rows have the same id.";
            return false;
        }

        error = string.Empty;
        return true;
    }

    /// <summary>Reads MDBList's <c>{movies, shows}</c> answer.</summary>
    /// <param name="json">Response body.</param>
    /// <returns>The entries, films and shows in list order (by rank when given).</returns>
    public static IReadOnlyList<ListEntry> ParseMdbList(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            IEnumerable<(long Rank, ListEntry Entry)> Read(string name, string type) =>
                root.Arr(name).Select((e, i) => (
                    e.Long("rank") ?? i,
                    new ListEntry(type, e.Long("id") ?? e.Get("ids").Long("tmdb"), e.Long("tvdb_id") ?? e.Get("ids").Long("tvdb"), e.Str("imdb_id") ?? e.Get("ids").Str("imdb"))));
            return Read("movies", "movie").Concat(Read("shows", "tv"))
                .OrderBy(x => x.Rank)
                .Select(x => x.Entry)
                .Take(MaxEntries)
                .ToList();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>Reads one page of TMDB's list details.</summary>
    /// <param name="json">Response body.</param>
    /// <returns>The entries and the number of pages (1 when not paged).</returns>
    public static (IReadOnlyList<ListEntry> Entries, int Pages) ParseTmdb(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var entries = root.Arr("items")
                .Select(e => e.Str("media_type") switch
                {
                    "movie" => new ListEntry("movie", e.Long("id"), null, null),
                    "tv" => new ListEntry("tv", e.Long("id"), null, null),
                    _ => null,
                })
                .OfType<ListEntry>()
                .ToList();
            return (entries, Math.Max(1, root.Int("total_pages") ?? 1));
        }
        catch (JsonException)
        {
            return ([], 1);
        }
    }

    /// <summary>
    /// The list's entries, from the cache or the service. A failed fetch keeps
    /// the last good copy, so a short outage doesn't empty everyone's row.
    /// </summary>
    /// <param name="source">The parsed list.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The entries; empty when unknown.</returns>
    public async Task<IReadOnlyList<ListEntry>> EntriesAsync(ListSource source, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        var key = source.Kind + source.Path;
        if (_cache.TryGetValue(key, out var hit) && _clock() - hit.At < CacheFor)
        {
            return hit.Entries;
        }

        IReadOnlyList<ListEntry>? fresh = null;
        if (source.Kind == IntegrationKind.MdbList)
        {
            var r = await _client.SendAsync(IntegrationKind.MdbList, HttpMethod.Get, $"https://api.mdblist.com{source.Path}?limit={MaxEntries}", null, cancellationToken).ConfigureAwait(false);
            fresh = r.Ok ? ParseMdbList(r.Body) : null;
        }
        else
        {
            var all = new List<ListEntry>();
            for (var page = 1; page <= 10 && all.Count < MaxEntries; page++)
            {
                var r = await _client.SendAsync(IntegrationKind.Tmdb, HttpMethod.Get, $"https://api.themoviedb.org/3{source.Path}?page={page}", null, cancellationToken).ConfigureAwait(false);
                if (!r.Ok)
                {
                    all = page == 1 ? null : all;
                    break;
                }

                var (entries, pages) = ParseTmdb(r.Body);
                all.AddRange(entries);
                if (page >= pages || entries.Count == 0)
                {
                    break;
                }
            }

            fresh = all?.Take(MaxEntries).ToList();
        }

        if (fresh is null)
        {
            return hit.Entries ?? [];
        }

        _cache[key] = (_clock(), fresh);
        return fresh;
    }

    /// <summary>
    /// The library items for a row that <paramref name="user"/> may see, in list order.
    /// </summary>
    /// <param name="user">The viewer.</param>
    /// <param name="source">The parsed list.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Item ids ("N" format), at most <see cref="MaxShown"/>.</returns>
    public async Task<IReadOnlyList<string>> ItemsForAsync(Jellyfin.Database.Implementations.Entities.User user, ListSource source, CancellationToken cancellationToken)
    {
        var entries = await EntriesAsync(source, cancellationToken).ConfigureAwait(false);
        return Match(entries, e => _index.FindVisible(user, e.MediaType, e.Tmdb, e.Tvdb, e.Imdb)?.Id);
    }

    /// <summary>Maps entries to item ids, keeping order and dropping misses and repeats.</summary>
    /// <param name="entries">The list.</param>
    /// <param name="find">The library item for an entry, if the viewer has it.</param>
    /// <returns>Item ids.</returns>
    public static IReadOnlyList<string> Match(IEnumerable<ListEntry> entries, Func<ListEntry, Guid?> find)
    {
        ArgumentNullException.ThrowIfNull(find);
        return entries
            .Select(find)
            .OfType<Guid>()
            .Distinct()
            .Take(MaxShown)
            .Select(g => g.ToString("N", CultureInfo.InvariantCulture))
            .ToList();
    }

    /// <summary>Forgets cached lists (after the admin changes the rows).</summary>
    public void Clear() => _cache.Clear();

    // mdblist.com/lists/{user}/{slug}: user names and slugs are letters, digits, - and _.
    [GeneratedRegex(@"^/lists/([A-Za-z0-9_\-]{1,64})/([A-Za-z0-9_\-]{1,128})$")]
    private static partial Regex MdbUserList();

    // mdblist.com/lists/{numeric id}
    [GeneratedRegex(@"^/lists/(\d{1,12})$")]
    private static partial Regex MdbIdList();

    // themoviedb.org/list/{id} or /list/{id}-name
    [GeneratedRegex(@"^/list/(\d{1,12})(?:-[A-Za-z0-9_\-]*)?$")]
    private static partial Regex TmdbList();

    [GeneratedRegex(@"^(\d{1,12})$")]
    private static partial Regex TmdbBare();

    [GeneratedRegex("^[0-9a-f]{8}$")]
    private static partial Regex RowId();
}
