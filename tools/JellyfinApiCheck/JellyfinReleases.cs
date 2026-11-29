// Lumara Companion for Jellyfin
// Copyright (C) 2026 Lumara
// Licensed under the GNU General Public License v3.0 (see LICENSE).

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;

namespace JellyfinApiCheck;

/// <summary>
/// Jellyfin's public assemblies for each server release, from the NuGet packages Jellyfin
/// publishes with every release (the same files plugins compile against). Only
/// <c>api.nuget.org</c> is contacted, and only the DLLs under <c>lib/</c> are kept.
/// </summary>
internal sealed class JellyfinReleases : IDisposable
{
    /// <summary>The packages whose assemblies a plugin can reference.</summary>
    private static readonly string[] Packages =
    [
        "jellyfin.controller", "jellyfin.common", "jellyfin.model", "jellyfin.data",
        "jellyfin.database.implementations", "jellyfin.extensions", "jellyfin.naming",
        "jellyfin.mediaencoding.keyframes",
    ];

    private const string Feed = "https://api.nuget.org/v3-flatcontainer/";

    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromMinutes(2) };
    private readonly string _cache;

    /// <summary>Initializes a new instance of the <see cref="JellyfinReleases"/> class.</summary>
    /// <param name="cache">Folder for downloaded assemblies (one sub-folder per release).</param>
    public JellyfinReleases(string cache)
    {
        _cache = Path.GetFullPath(cache);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("JellyfinApiCheck/1.0");
    }

    /// <summary>Every stable Jellyfin release from <paramref name="oldest"/> on.</summary>
    /// <param name="oldest">The oldest release worth checking.</param>
    /// <returns>Release versions, oldest first.</returns>
    public async Task<IReadOnlyList<Version>> StableSinceAsync(Version oldest)
    {
        using var doc = JsonDocument.Parse(await _http.GetStringAsync(new Uri(Feed + "jellyfin.controller/index.json")).ConfigureAwait(false));
        return doc.RootElement.GetProperty("versions").EnumerateArray()
            .Select(v => v.GetString() ?? string.Empty)
            // Release candidates ("12.0.0-rc1") are skipped: nobody installs plugins on them for long.
            .Where(v => !v.Contains('-', StringComparison.Ordinal))
            .Select(v => Version.TryParse(v, out var parsed) ? parsed : null)
            .OfType<Version>()
            .Where(v => v >= oldest)
            .Order()
            .ToList();
    }

    /// <summary>A folder holding the release's Jellyfin assemblies, downloading them once.</summary>
    /// <param name="release">The release.</param>
    /// <returns>The folder.</returns>
    public async Task<string> AssembliesAsync(Version release)
    {
        var name = Normalize(release);
        var dir = Path.Combine(_cache, name);
        var done = Path.Combine(dir, ".complete");
        if (File.Exists(done))
        {
            return dir;
        }

        Directory.CreateDirectory(dir);
        foreach (var package in Packages)
        {
            var url = new Uri($"{Feed}{package}/{name}/{package}.{name}.nupkg");
            using var response = await _http.GetAsync(url).ConfigureAwait(false);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                // Older releases don't have every package (e.g. Jellyfin.Database.Implementations).
                continue;
            }

            response.EnsureSuccessStatusCode();
            using var zip = new ZipArchive(await response.Content.ReadAsStreamAsync().ConfigureAwait(false), ZipArchiveMode.Read);
            foreach (var entry in zip.Entries.Where(e => e.FullName.StartsWith("lib/", StringComparison.Ordinal) && e.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)))
            {
                // Only the bare file name is used, so no entry can write outside the folder.
                await entry.ExtractToFileAsync(Path.Combine(dir, Path.GetFileName(entry.Name)), overwrite: true).ConfigureAwait(false);
            }
        }

        await File.WriteAllTextAsync(done, string.Empty).ConfigureAwait(false);
        return dir;
    }

    /// <summary>NuGet's spelling of a release ("12.4.0", "10.11.11").</summary>
    /// <param name="release">The release.</param>
    /// <returns>The version text.</returns>
    public static string Normalize(Version release)
    {
        ArgumentNullException.ThrowIfNull(release);
        return $"{release.Major}.{release.Minor}.{Math.Max(0, release.Build)}";
    }

    /// <inheritdoc />
    public void Dispose() => _http.Dispose();
}
