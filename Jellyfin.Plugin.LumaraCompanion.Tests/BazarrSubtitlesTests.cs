// Lumara Companion for Jellyfin
// Copyright (C) 2026 Lumara
// Licensed under the GNU General Public License v3.0 (see LICENSE).

using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.LumaraCompanion.Configuration;
using Jellyfin.Plugin.LumaraCompanion.Integrations;
using Jellyfin.Plugin.LumaraCompanion.Integrations.Arr;
using Jellyfin.Plugin.LumaraCompanion.Security;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using Xunit;

namespace Jellyfin.Plugin.LumaraCompanion.Tests;

/// <summary>
/// The search and download through Bazarr, against a stand-in that answers in
/// the shapes of Bazarr 1.6.3 and Radarr 6.
/// </summary>
public sealed class BazarrSubtitlesTests : IDisposable
{
    private const string Token = "bazarr-own-token";

    private const string Results = """
        {"data":[
          {"subtitle":"bazarr-own-token","provider":"opensubtitlescom","language":"en","score":97,"forced":"False","hearing_impaired":"True","original_format":"False","matches":["hash"],"release_info":["Echo.2024.1080p"]},
          {"subtitle":"second","provider":"podnapisi","language":"pt-BR","score":61,"forced":"True","hearing_impaired":"False","original_format":"True","matches":["title"],"release_info":[]},
          {"subtitle":"","provider":"broken","language":"en"}]}
        """;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "lumara-bazarr-tests-" + Guid.NewGuid().ToString("N"));
    private readonly PluginConfiguration _config = new();
    private readonly StandIn _apps = new();
    private readonly List<Guid> _refreshed = [];
    private readonly Movie _movie = new() { Id = Guid.NewGuid(), Path = "/media/films/Echo (2024)/Echo.mkv" };

    public BazarrSubtitlesTests()
    {
        _movie.ProviderIds["Tmdb"] = "438631";
        _apps.Answers["/api/v3/movie?tmdbId=438631"] = (200, """[{"id":7,"tmdbId":438631,"movieFile":{"relativePath":"Echo.mkv"}}]""");
        _apps.Answers["/api/providers/movies?radarrid=7"] = (200, Results);
        _apps.Answers["/api/movies?radarrid[]=7"] = (200, """{"data":[{"profileId":1,"subtitles":[]}]}""");
    }

    public void Dispose()
    {
        _apps.Dispose();
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, true);
        }
    }

    private BazarrSubtitles Service(TimeSpan? answerWithin = null)
    {
        var integrations = new IntegrationService(new SecretProtector(Path.Combine(_dir, "keys")), () => _config, () => { }, null);
        integrations.Set(IntegrationKind.Bazarr, "http://bazarr.test:6767", "bazarr-key");
        integrations.Set(IntegrationKind.Radarr, "http://radarr.test:7878", "radarr-key");
        var client = new ServiceClient(integrations, new HttpClient(_apps));
        return new BazarrSubtitles(client, new ArrTools(client), i => _refreshed.Add(i.Id), answerWithin ?? TimeSpan.FromSeconds(20), TimeSpan.FromMilliseconds(5));
    }

    [Fact]
    public async Task ResultsComeWithoutBazarrsToken()
    {
        var found = await Service().SearchAsync(_movie, CancellationToken.None);

        Assert.False(found.Searching);
        Assert.Null(found.Problem);
        Assert.Equal(2, found.Items.Count);
        var first = found.Items[0];
        Assert.Equal(("Echo.2024.1080p", "opensubtitlescom", "en", 97), (first.Name, first.Provider, first.Language, first.Score));
        Assert.True(first.Exact && first.HearingImpaired && !first.Forced);
        Assert.True(found.Items[1].Forced && !found.Items[1].Exact);
        Assert.Equal(string.Empty, found.Items[1].Name);
        Assert.DoesNotContain(Token, JsonSerializer.Serialize(found), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AskingAgainDoesNotSearchAgain()
    {
        var service = Service();
        var first = await service.SearchAsync(_movie, CancellationToken.None);
        var second = await service.SearchAsync(_movie, CancellationToken.None);
        Assert.Equal(first.Items[0].Id, second.Items[0].Id);
        Assert.Equal(1, _apps.Count("/api/providers/movies?radarrid=7"));
    }

    [Fact]
    public async Task ASlowSearchSaysSoAndIsJoined()
    {
        _apps.Hold = new TaskCompletionSource();
        var service = Service(TimeSpan.FromMilliseconds(20));
        Assert.True((await service.SearchAsync(_movie, CancellationToken.None)).Searching);
        Assert.True((await service.SearchAsync(_movie, CancellationToken.None)).Searching);
        _apps.Hold.SetResult();

        SubtitleSearch found;
        var tries = 0;
        do
        {
            found = await service.SearchAsync(_movie, CancellationToken.None);
        }
        while (found.Searching && tries++ < 500);

        Assert.Equal(2, found.Items.Count);
        Assert.Equal(1, _apps.Count("/api/providers/movies?radarrid=7"));
    }

    [Theory]
    [InlineData(500, "\"All providers are throttled\"", BazarrProblem.Providers)]
    [InlineData(500, "\"Movie file not found. Path mapping issue?\"", BazarrProblem.FileMissing)]
    [InlineData(404, "\"Movie not found\"", BazarrProblem.NotInBazarr)]
    [InlineData(401, "", BazarrProblem.Failed)]
    [InlineData(200, "<html>a sign-in page</html>", BazarrProblem.Failed)]
    public async Task ProblemsAreNamedAndNotRemembered(int status, string body, string problem)
    {
        _apps.Answers["/api/providers/movies?radarrid=7"] = (status, body);
        var service = Service();
        Assert.Equal(problem, (await service.SearchAsync(_movie, CancellationToken.None)).Problem);

        _apps.Answers["/api/providers/movies?radarrid=7"] = (200, Results);
        Assert.Equal(2, (await service.SearchAsync(_movie, CancellationToken.None)).Items.Count);
    }

    [Fact]
    public async Task NothingFoundTellsAMissingProfileApart()
    {
        _apps.Answers["/api/providers/movies?radarrid=7"] = (200, """{"data":[]}""");
        var service = Service();
        Assert.Null((await service.SearchAsync(_movie, CancellationToken.None)).Problem);

        _apps.Answers["/api/movies?radarrid[]=7"] = (200, """{"data":[{"profileId":null,"subtitles":[]}]}""");
        Assert.Equal(BazarrProblem.NoProfile, (await service.SearchAsync(_movie, CancellationToken.None)).Problem);
    }

    [Fact]
    public async Task TitlesRadarrDoesNotHaveAreNotSearched()
    {
        _apps.Answers["/api/v3/movie?tmdbId=438631"] = (200, "[]");
        Assert.Equal(BazarrProblem.NotInArr, (await Service().SearchAsync(_movie, CancellationToken.None)).Problem);

        _apps.Answers["/api/v3/movie?tmdbId=438631"] = (200, """[{"id":7,"movieFile":{"relativePath":"Echo.2160p.mkv"}}]""");
        Assert.Equal(BazarrProblem.OtherFile, (await Service().SearchAsync(_movie, CancellationToken.None)).Problem);
        Assert.Equal(0, _apps.Count("/api/providers/movies?radarrid=7"));
    }

    [Fact]
    public async Task ADownloadSendsTheTokenAndRefreshesTheTitle()
    {
        var service = Service();
        var hit = (await service.SearchAsync(_movie, CancellationToken.None)).Items[0];
        _apps.OnPost = () => _apps.Answers["/api/movies?radarrid[]=7"] = (200, """{"data":[{"profileId":1,"subtitles":[{"path":"/films/Echo.en.srt","file_size":900}]}]}""");

        Assert.True(service.Start(_movie, hit.Id));
        Assert.Equal("done", (await service.StateAsync(_movie, hit.Id, CancellationToken.None))?.State);
        Assert.Equal(new[] { _movie.Id }, _refreshed);
        Assert.Equal("/api/providers/movies", _apps.PostedTo);
        Assert.Contains("radarrid=7", _apps.Posted, StringComparison.Ordinal);
        Assert.Contains("hi=True", _apps.Posted, StringComparison.Ordinal);
        Assert.Contains("forced=False", _apps.Posted, StringComparison.Ordinal);
        Assert.Contains("subtitle=" + Token, _apps.Posted, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ADownloadThatNeverArrivesFails()
    {
        var service = Service();
        var hit = (await service.SearchAsync(_movie, CancellationToken.None)).Items[0];
        Assert.True(service.Start(_movie, hit.Id));
        Assert.Equal("failed", (await service.StateAsync(_movie, hit.Id, CancellationToken.None))?.State);
        Assert.Empty(_refreshed);
    }

    // The same subtitle again: its file stays as it was, only the history grows.
    [Theory]
    [InlineData(2, "opensubtitlescom", "done")]
    [InlineData(1, "opensubtitlescom", "failed")]
    [InlineData(2, "podnapisi", "failed")]
    public async Task ADownloadThatChangesNoFileShowsInTheHistory(int action, string provider, string state)
    {
        const string History = "/api/movies/history?radarrid=7";
        const string Earlier = """{"action":2,"provider":"opensubtitlescom"}""";
        _apps.Answers["/api/movies?radarrid[]=7"] = (200, """{"data":[{"profileId":1,"subtitles":[{"path":"/films/Echo.en.srt","file_size":900}]}]}""");
        _apps.Answers[History] = (200, $$"""{"data":[{{Earlier}}],"total":40}""");
        _apps.OnPost = () => _apps.Answers[History] = (200, $$"""{"data":[{"action":{{action}},"provider":"{{provider}}"},{{Earlier}}],"total":41}""");
        var service = Service();
        var hit = (await service.SearchAsync(_movie, CancellationToken.None)).Items[0];

        Assert.True(service.Start(_movie, hit.Id));
        Assert.Equal(state, (await service.StateAsync(_movie, hit.Id, CancellationToken.None))?.State);
        Assert.Equal(state == "done" ? 1 : 0, _refreshed.Count);
    }

    [Fact]
    public async Task OnlyResultsOfThisTitleCanBeDownloaded()
    {
        var service = Service();
        var hit = (await service.SearchAsync(_movie, CancellationToken.None)).Items[0];
        var other = new Movie { Id = Guid.NewGuid() };

        Assert.False(service.Start(_movie, Guid.NewGuid().ToString("N")));
        Assert.False(service.Start(_movie, Token));
        Assert.False(service.Start(other, hit.Id));
        Assert.Null(await service.StateAsync(_movie, hit.Id, CancellationToken.None));
        Assert.Null(_apps.PostedTo);
    }

    [Theory]
    [InlineData("/data/films/Echo.mkv", """{"relativePath":"Echo.mkv"}""", true)]
    [InlineData("D:\\Films\\Echo.mkv", """{"path":"/films/echo.mkv"}""", true)]
    [InlineData("/data/Echo.mkv", """{"relativePath":"Season 1/Other.mkv"}""", false)]
    [InlineData("/data/Echo.mkv", "{}", true)]
    [InlineData(null, """{"relativePath":"Echo.mkv"}""", true)]
    public void FilesAreComparedByName(string? path, string file, bool same)
    {
        using var doc = JsonDocument.Parse(file);
        Assert.Equal(same, BazarrSubtitles.SameFile(path, doc.RootElement));
    }

    private sealed class StandIn : HttpMessageHandler
    {
        private readonly List<string> _asked = [];

        public Dictionary<string, (int Status, string Body)> Answers { get; } = [];

        public TaskCompletionSource? Hold { get; set; }

        public Action? OnPost { get; set; }

        public string? PostedTo { get; private set; }

        public string Posted { get; private set; } = string.Empty;

        public int Count(string path)
        {
            lock (_asked)
            {
                return _asked.FindAll(p => p == path).Count;
            }
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = Uri.UnescapeDataString(request.RequestUri!.PathAndQuery);
            lock (_asked)
            {
                _asked.Add(path);
            }

            if (request.Method == HttpMethod.Post)
            {
                Posted = await request.Content!.ReadAsStringAsync(cancellationToken);
                PostedTo = path;
                OnPost?.Invoke();
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            if (Hold is { } hold && path.StartsWith("/api/providers", StringComparison.Ordinal))
            {
                await hold.Task.WaitAsync(cancellationToken);
            }

            var (status, body) = Answers.TryGetValue(path, out var a) ? a : (404, string.Empty);
            return new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }
}
