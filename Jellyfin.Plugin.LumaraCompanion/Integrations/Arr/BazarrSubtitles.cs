// Lumara Companion for Jellyfin
// Copyright (C) 2026 Lumara
// Licensed under the GNU General Public License v3.0 (see LICENSE).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;

namespace Jellyfin.Plugin.LumaraCompanion.Integrations.Arr;

/// <summary>One subtitle file Bazarr found.</summary>
/// <param name="Id">The plugin's own id for it, sent back to download it.</param>
/// <param name="Name">The release it was made for (empty when the provider doesn't say).</param>
/// <param name="Provider">Bazarr's name for the provider ("opensubtitlescom").</param>
/// <param name="Language">Language code ("en", "pt-BR").</param>
/// <param name="Score">How well Bazarr thinks it fits, 0 to 100.</param>
/// <param name="Exact">Made for exactly this file.</param>
/// <param name="Forced">Only the lines in another language.</param>
/// <param name="HearingImpaired">Describes sounds as well.</param>
public sealed record SubtitleHit(string Id, string Name, string Provider, string Language, int Score, bool Exact, bool Forced, bool HearingImpaired);

/// <summary>Where a search stands.</summary>
/// <param name="Searching">Still looking: ask again.</param>
/// <param name="Items">What was found, best first, in every language Bazarr looks for.</param>
/// <param name="Problem">Why Bazarr couldn't search (one of <see cref="BazarrProblem"/>), or <c>null</c>.</param>
public sealed record SubtitleSearch(bool Searching, IReadOnlyList<SubtitleHit> Items, string? Problem);

/// <summary>Where a download stands: "working", "done" or "failed".</summary>
/// <param name="State">The state.</param>
public sealed record SubtitleFetch(string State);

/// <summary>The reasons a search can't be done. Apps have a sentence for each.</summary>
public static class BazarrProblem
{
    /// <summary>Radarr or Sonarr, where Bazarr gets its titles from, doesn't have this one (or isn't set up).</summary>
    public const string NotInArr = "not_in_arr";

    /// <summary>Radarr or Sonarr has another file of this title.</summary>
    public const string OtherFile = "other_file";

    /// <summary>Bazarr doesn't have the title yet.</summary>
    public const string NotInBazarr = "not_in_bazarr";

    /// <summary>The title has no language profile in Bazarr, so it looks for nothing.</summary>
    public const string NoProfile = "no_profile";

    /// <summary>Bazarr can't find the file (its path mapping is wrong).</summary>
    public const string FileMissing = "file_missing";

    /// <summary>No provider is on, or all of them are resting after too many requests.</summary>
    public const string Providers = "providers";

    /// <summary>The providers took too long.</summary>
    public const string Slow = "slow";

    /// <summary>Bazarr didn't answer, or answered with something else.</summary>
    public const string Failed = "failed";
}

/// <summary>
/// Finds and downloads subtitles for one film or episode through Bazarr, the way
/// its own "Manual search" does.
/// </summary>
/// <remarks>
/// <para>
/// Bazarr knows titles by their Radarr and Sonarr ids, so those are looked up
/// first. Then <c>GET /api/providers/movies?radarrid=</c> or
/// <c>/api/providers/episodes?episodeid=</c> asks every provider while the caller
/// waits, which can take a minute and more. So the search runs on its own here, and
/// an app that's told "still searching" asks again; no request has to stay open
/// longer than a reverse proxy allows.
/// </para>
/// <para>
/// The <c>subtitle</c> value Bazarr hands out for a result <b>never leaves the
/// plugin</b>, and none is ever taken from an app. In 1.6 it's a random key, but
/// older versions sent a pickled Python object and unpickled whatever came back:
/// passing one on from a client would let that person run code on the Bazarr
/// server. Apps get an id of ours instead.
/// </para>
/// <para>
/// A download (<c>POST</c> to the same address, as form fields) only queues a job,
/// and Bazarr doesn't say how it went. So the title's subtitle files and its history
/// are watched, and then Jellyfin is told to look at the title again. The files alone
/// aren't enough: downloading what's already there leaves them exactly as they were,
/// while the history gets an entry for every download that worked.
/// Source: bazarr/api/providers/, bazarr/api/movies/history.py,
/// bazarr/api/episodes/history.py and bazarr/subtitles/manual.py in
/// https://github.com/morpheus65535/bazarr (1.6.3).
/// </para>
/// </remarks>
public sealed class BazarrSubtitles : IDisposable
{
    /// <summary>The most results kept for a title (all languages together).</summary>
    private const int MostHits = 300;

    /// <summary>The longest release name passed on.</summary>
    private const int MostName = 300;

    // Under HttpClient's own limit of 100 seconds, which would win otherwise.
    private static readonly TimeSpan SearchTime = TimeSpan.FromSeconds(90);

    // Bazarr forgets what it found after an hour (its subtitle cache), and
    // providers get new files: an old list is searched for again well before.
    private static readonly TimeSpan KeepFor = TimeSpan.FromMinutes(10);

    private const int Looks = 30;

    // Bazarr's number for "downloaded by hand" in its history (history_log_movie(2, ...)).
    private const long ByHand = 2;

    private readonly ServiceClient _client;
    private readonly ArrTools _arr;
    private readonly Action<BaseItem> _refresh;
    private readonly TimeSpan _answerWithin;
    private readonly TimeSpan _lookEvery;

    private readonly Lock _gate = new();
    private readonly Dictionary<string, Search> _searches = [];
    private readonly Dictionary<string, Fetch> _fetches = [];

    // Every search asks all of Bazarr's providers, which count requests: a few
    // people opening the menu at once shouldn't use up the day's allowance.
    private readonly SemaphoreSlim _atOnce = new(2);

    /// <summary>
    /// Initializes a new instance of the <see cref="BazarrSubtitles"/> class.
    /// </summary>
    /// <param name="client">Service client.</param>
    /// <param name="arr">Matches titles to Radarr and Sonarr.</param>
    /// <param name="refresh">Has Jellyfin look at a title again.</param>
    /// <param name="answerWithin">How long one question waits for the outcome (8 seconds).</param>
    /// <param name="lookEvery">How often to look whether a download has arrived (2 seconds).</param>
    public BazarrSubtitles(ServiceClient client, ArrTools arr, Action<BaseItem> refresh, TimeSpan? answerWithin = null, TimeSpan? lookEvery = null)
    {
        _client = client;
        _arr = arr;
        _refresh = refresh;
        _answerWithin = answerWithin ?? TimeSpan.FromSeconds(8);
        _lookEvery = lookEvery ?? TimeSpan.FromSeconds(2);
    }

    /// <summary>Gets a value indicating whether Bazarr is set up.</summary>
    public bool Available => _client.Integrations.IsConfigured(IntegrationKind.Bazarr);

    /// <inheritdoc />
    public void Dispose() => _atOnce.Dispose();

    /// <summary>
    /// Searches for a title's subtitles, or joins the search that's running.
    /// </summary>
    /// <param name="item">A film or episode.</param>
    /// <param name="cancellationToken">Stops the waiting, not the search.</param>
    /// <returns>The results, or "still searching" after a few seconds.</returns>
    public async Task<SubtitleSearch> SearchAsync(BaseItem item, CancellationToken cancellationToken)
    {
        var key = Key(item);
        Search search;
        lock (_gate)
        {
            Tidy();
            if (!_searches.TryGetValue(key, out search!))
            {
                search = new Search(DateTime.UtcNow, Task.Run(() => SearchNow(item), CancellationToken.None));
                _searches[key] = search;
            }
        }

        if (!await Within(search.Task, cancellationToken).ConfigureAwait(false))
        {
            return new SubtitleSearch(true, [], null);
        }

        var found = await search.Task.ConfigureAwait(false);
        if (found.Hits.Count == 0)
        {
            // Nothing worth keeping: the next question may come right after
            // someone put Bazarr's settings right.
            lock (_gate)
            {
                if (_searches.TryGetValue(key, out var now) && ReferenceEquals(now, search))
                {
                    _searches.Remove(key);
                }
            }
        }

        return new SubtitleSearch(false, found.Hits.Select(h => h.Shown).ToList(), found.Problem);
    }

    /// <summary>
    /// Starts downloading one of the results. Asking twice doesn't download twice.
    /// </summary>
    /// <param name="item">The film or episode it was found for.</param>
    /// <param name="hitId">The result's id.</param>
    /// <returns>False when there's no such result (any more) for this title.</returns>
    public bool Start(BaseItem item, string hitId)
    {
        lock (_gate)
        {
            Tidy();
            if (_fetches.TryGetValue(hitId, out var running) && !running.Task.IsCompleted)
            {
                return running.ItemId == item.Id;
            }

            if (!_searches.TryGetValue(Key(item), out var search) || !search.Task.IsCompletedSuccessfully)
            {
                return false;
            }

            var found = search.Task.Result;
            if (found.Target is not { } target || found.Hits.FirstOrDefault(h => h.Shown.Id == hitId) is not { } hit)
            {
                return false;
            }

            _fetches[hitId] = new Fetch(item.Id, DateTime.UtcNow, Task.Run(() => FetchNow(item, target, hit), CancellationToken.None));
            return true;
        }
    }

    /// <summary>How a download is going.</summary>
    /// <param name="item">The film or episode.</param>
    /// <param name="hitId">The result's id.</param>
    /// <param name="cancellationToken">Stops the waiting, not the download.</param>
    /// <returns>The state, after a few seconds at most, or <c>null</c> when none was started.</returns>
    public async Task<SubtitleFetch?> StateAsync(BaseItem item, string hitId, CancellationToken cancellationToken)
    {
        Fetch? fetch;
        lock (_gate)
        {
            _fetches.TryGetValue(hitId, out fetch);
        }

        if (fetch is null || fetch.ItemId != item.Id)
        {
            return null;
        }

        if (!await Within(fetch.Task, cancellationToken).ConfigureAwait(false))
        {
            return new SubtitleFetch("working");
        }

        return new SubtitleFetch(await fetch.Task.ConfigureAwait(false) ? "done" : "failed");
    }

    // New settings (another Bazarr) make a new search.
    private string Key(BaseItem item) =>
        item.Id.ToString("N") + "#" + _client.Integrations.Revision.ToString(CultureInfo.InvariantCulture);

    private void Tidy()
    {
        var old = DateTime.UtcNow - KeepFor;
        foreach (var key in _searches.Where(s => s.Value.Task.IsFaulted || (s.Value.At < old && s.Value.Task.IsCompleted)).Select(s => s.Key).ToList())
        {
            _searches.Remove(key);
        }

        foreach (var key in _fetches.Where(f => f.Value.At < old && f.Value.Task.IsCompleted).Select(f => f.Key).ToList())
        {
            _fetches.Remove(key);
        }
    }

    private async Task<bool> Within(Task task, CancellationToken cancellationToken) =>
        await Task.WhenAny(task, Task.Delay(_answerWithin, cancellationToken)).ConfigureAwait(false) == task;

    private async Task<Found> SearchNow(BaseItem item)
    {
        await _atOnce.WaitAsync().ConfigureAwait(false);
        try
        {
            var (target, problem) = await FindTarget(item).ConfigureAwait(false);
            if (target is null)
            {
                return new Found(null, [], problem);
            }

            var response = await _client.SendAsync(IntegrationKind.Bazarr, HttpMethod.Get, target.ProvidersPath, null, CancellationToken.None, timeout: SearchTime).ConfigureAwait(false);
            using var doc = response.Json();
            if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return new Found(target, [], ProblemOf(response));
            }

            var hits = doc.RootElement.Arr("data").Select(Read).OfType<Hit>().Take(MostHits).ToList();
            if (hits.Count == 0 && await HasNoProfile(target).ConfigureAwait(false))
            {
                return new Found(target, [], BazarrProblem.NoProfile);
            }

            return new Found(target, hits, null);
        }
        finally
        {
            _atOnce.Release();
        }
    }

    private async Task<(Target? Target, string? Problem)> FindTarget(BaseItem item)
    {
        if (item is Movie movie)
        {
            if (await _arr.FindMovie(movie, CancellationToken.None).ConfigureAwait(false) is not { } m || m.Long("id") is not { } id)
            {
                return (null, BazarrProblem.NotInArr);
            }

            return SameFile(item.Path, m.Get("movieFile"))
                ? (new Target(id, null), null)
                : (null, BazarrProblem.OtherFile);
        }

        if (item is Episode { ParentIndexNumber: { } season, IndexNumber: { } number, Series: { } series })
        {
            if (await _arr.FindSeries(series, CancellationToken.None).ConfigureAwait(false) is not { } s || s.Long("id") is not { } seriesId)
            {
                return (null, BazarrProblem.NotInArr);
            }

            var path = string.Create(CultureInfo.InvariantCulture, $"/api/v3/episode?seriesId={seriesId}&seasonNumber={season}&includeEpisodeFile=true");
            using var doc = (await _client.SendAsync(IntegrationKind.Sonarr, HttpMethod.Get, path, null, CancellationToken.None).ConfigureAwait(false)).Json();
            var episode = doc?.RootElement.Arr().FirstOrDefault(e => e.Long("seasonNumber") == season && e.Long("episodeNumber") == number) ?? default;
            if (episode.Long("id") is not { } id)
            {
                return (null, BazarrProblem.NotInArr);
            }

            return SameFile(item.Path, episode.Get("episodeFile"))
                ? (new Target(id, seriesId), null)
                : (null, BazarrProblem.OtherFile);
        }

        return (null, BazarrProblem.NotInArr);
    }

    /// <summary>
    /// Whether the app's file is the one being watched, by name only: containers
    /// often see the same folder under different paths. Bazarr saves next to
    /// Radarr's or Sonarr's file, so for another version of a film the subtitles
    /// would end up with the wrong one.
    /// </summary>
    /// <param name="path">Jellyfin's path.</param>
    /// <param name="file">Radarr's movieFile or Sonarr's episodeFile.</param>
    /// <returns>False only when both names are known and differ.</returns>
    internal static bool SameFile(string? path, JsonElement file)
    {
        var theirs = NameOf(file.Str("relativePath") ?? file.Str("path"));
        var ours = NameOf(path);
        return theirs.Length == 0 || ours.Length == 0 || string.Equals(theirs, ours, StringComparison.OrdinalIgnoreCase);
    }

    // Not Path.GetFileName: the app may run on another system than Jellyfin.
    private static string NameOf(string? path) => path is null ? string.Empty : path[(path.LastIndexOfAny(['/', '\\']) + 1)..];

    private static Hit? Read(JsonElement e)
    {
        var token = e.Str("subtitle");
        var provider = e.Str("provider");
        if (string.IsNullOrEmpty(token) || string.IsNullOrEmpty(provider))
        {
            return null;
        }

        var name = e.Arr("release_info").Select(r => r.ValueKind == JsonValueKind.String ? r.GetString()?.Trim() : null).FirstOrDefault(r => !string.IsNullOrEmpty(r)) ?? string.Empty;
        var exact = e.Arr("matches").Any(m => m.ValueKind == JsonValueKind.String && m.GetString() == "hash");
        var shown = new SubtitleHit(
            Guid.NewGuid().ToString("N"),
            name.Length > MostName ? name[..MostName] : name,
            provider,
            e.Str("language") ?? string.Empty,
            (int)Math.Clamp(e.Long("score") ?? 0, 0, 100),
            exact,
            Yes(e, "forced"),
            Yes(e, "hearing_impaired"));
        return new Hit(shown, token, Yes(e, "original_format"));
    }

    // Bazarr writes these as the words "True" and "False".
    private static bool Yes(JsonElement e, string name) =>
        e.Bool(name) || string.Equals(e.Str(name), "true", StringComparison.OrdinalIgnoreCase);

    private static string ProblemOf(ServiceResponse response) => response.Status switch
    {
        ServiceResponse.TimedOut => BazarrProblem.Slow,
        404 => BazarrProblem.NotInBazarr,
        500 when response.Body.Contains("throttled", StringComparison.OrdinalIgnoreCase) => BazarrProblem.Providers,
        500 when response.Body.Contains("file not found", StringComparison.OrdinalIgnoreCase) => BazarrProblem.FileMissing,
        _ => BazarrProblem.Failed,
    };

    // An empty list is also what Bazarr answers for a title without a language profile.
    private async Task<bool> HasNoProfile(Target target)
    {
        using var doc = (await _client.SendAsync(IntegrationKind.Bazarr, HttpMethod.Get, target.TitlePath, null, CancellationToken.None).ConfigureAwait(false)).Json();
        var title = doc?.RootElement.Arr("data").FirstOrDefault() ?? default;
        return title.ValueKind == JsonValueKind.Object && title.Get("profileId").ValueKind is JsonValueKind.Null;
    }

    private async Task<bool> FetchNow(BaseItem item, Target target, Hit hit)
    {
        var before = await Files(target).ConfigureAwait(false);
        if (before is null)
        {
            return false;
        }

        var downloads = await Downloads(target, hit.Shown.Provider).ConfigureAwait(false);
        var form = new Dictionary<string, string>(target.Ids)
        {
            ["hi"] = Word(hit.Shown.HearingImpaired),
            ["forced"] = Word(hit.Shown.Forced),
            ["original_format"] = Word(hit.OriginalFormat),
            ["provider"] = hit.Shown.Provider,
            ["subtitle"] = hit.Token,
        };
        var asked = await _client.SendAsync(IntegrationKind.Bazarr, HttpMethod.Post, target.DownloadPath, null, CancellationToken.None, form: form, timeout: SearchTime).ConfigureAwait(false);
        if (!asked.Ok)
        {
            return false;
        }

        for (var i = 0; i < Looks; i++)
        {
            await Task.Delay(_lookEvery).ConfigureAwait(false);
            if ((await Files(target).ConfigureAwait(false) is { } now && now != before)
                || await Downloads(target, hit.Shown.Provider).ConfigureAwait(false) > downloads)
            {
                _refresh(item);
                return true;
            }
        }

        return false;
    }

    private static string Word(bool yes) => yes ? "True" : "False";

    // The subtitle files Bazarr sees for the title. The size is part of it, because a
    // better file in the same language replaces the old one under the same name.
    private async Task<string?> Files(Target target)
    {
        using var doc = (await _client.SendAsync(IntegrationKind.Bazarr, HttpMethod.Get, target.FilesPath, null, CancellationToken.None).ConfigureAwait(false)).Json();
        if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var files = doc.RootElement.Arr("data")
            .SelectMany(t => t.Arr("subtitles"))
            .Where(s => !string.IsNullOrEmpty(s.Str("path")))
            .Select(s => s.Str("path") + "|" + (s.Long("file_size") ?? 0).ToString(CultureInfo.InvariantCulture))
            .Order(StringComparer.Ordinal);
        return string.Join('\n', files);
    }

    // How many files somebody had Bazarr download for the title from this provider.
    // Null when Bazarr doesn't say: comparing with null is always false, so then
    // only the files count.
    private async Task<int?> Downloads(Target target, string provider)
    {
        using var doc = (await _client.SendAsync(IntegrationKind.Bazarr, HttpMethod.Get, target.HistoryPath, null, CancellationToken.None).ConfigureAwait(false)).Json();
        if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        return doc.RootElement.Arr("data").Count(d => d.Long("action") == ByHand && d.Str("provider") == provider);
    }

    /// <summary>A title as Bazarr knows it: a film's Radarr id, or an episode's and its show's Sonarr ids.</summary>
    private sealed record Target(long Id, long? SeriesId)
    {
        public string DownloadPath => SeriesId is null ? "/api/providers/movies" : "/api/providers/episodes";

        public string ProvidersPath => DownloadPath + (SeriesId is null ? "?radarrid=" : "?episodeid=") + Text(Id);

        public string FilesPath => (SeriesId is null ? "/api/movies?radarrid[]=" : "/api/episodes?episodeid[]=") + Text(Id);

        public string HistoryPath => (SeriesId is null ? "/api/movies/history?radarrid=" : "/api/episodes/history?episodeid=") + Text(Id);

        // Profiles belong to the show, not the episode.
        public string TitlePath => SeriesId is { } series ? "/api/series?seriesid[]=" + Text(series) : FilesPath;

        public Dictionary<string, string> Ids => SeriesId is { } series
            ? new() { ["seriesid"] = Text(series), ["episodeid"] = Text(Id) }
            : new() { ["radarrid"] = Text(Id) };

        private static string Text(long id) => id.ToString(CultureInfo.InvariantCulture);
    }

    private sealed record Hit(SubtitleHit Shown, string Token, bool OriginalFormat);

    private sealed record Found(Target? Target, IReadOnlyList<Hit> Hits, string? Problem);

    private sealed record Search(DateTime At, Task<Found> Task);

    private sealed record Fetch(Guid ItemId, DateTime At, Task<bool> Task);
}
