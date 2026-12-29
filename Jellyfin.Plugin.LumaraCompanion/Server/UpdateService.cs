// Lumara Companion for Jellyfin
// Copyright (C) 2026 Lumara
// Licensed under the GNU General Public License v3.0 (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Common.Updates;

namespace Jellyfin.Plugin.LumaraCompanion.Server;

/// <summary>
/// What Lumara shows about updates to this plugin (and so to Lumara Web,
/// which ships inside it).
/// </summary>
/// <param name="Installed">The running plugin version.</param>
/// <param name="Latest">The newest version in the catalogue this server can run, or
/// <c>null</c> when the catalogue couldn't be read.</param>
/// <param name="UpdateAvailable">A newer compatible version exists.</param>
/// <param name="AutoUpdate">Jellyfin's "Update Plugins" task installs new versions of
/// this plugin by itself.</param>
/// <param name="CheckedUtc">When the catalogue was last read, ISO 8601 UTC.</param>
/// <param name="Notes">What the newest version changes, as the catalogue says it
/// (Markdown; Lumara reads it as plain text).</param>
public sealed record UpdateStatus(
    string Installed,
    string? Latest,
    bool UpdateAvailable,
    bool AutoUpdate,
    string? CheckedUtc,
    string? Notes);

/// <summary>
/// The rules behind <see cref="UpdateService"/>, kept free of Jellyfin services so
/// they're unit tested.
/// </summary>
public static class UpdateRules
{
    /// <summary>How long a catalogue answer is reused. Jellyfin fetches every
    /// repository's manifest from GitHub each time; an hour keeps a page full of
    /// viewers pressing "Check for updates" from hammering it.</summary>
    public static readonly TimeSpan CacheFor = TimeSpan.FromHours(1);

    /// <summary>The longest notes passed on, in characters. The catalogue is
    /// written by whoever runs the repository, and every signed-in user can ask.</summary>
    public const int MaxNotes = 20000;

    /// <summary>The notes as they're passed on: <c>null</c> when empty, cut at the
    /// end of a line when they're too long.</summary>
    /// <param name="changelog">The catalogue's text.</param>
    /// <returns>The notes.</returns>
    public static string? Notes(string? changelog)
    {
        var text = changelog?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        if (text.Length <= MaxNotes)
        {
            return text;
        }

        var end = text.LastIndexOf('\n', MaxNotes);
        return end > 0 ? text[..end] : null;
    }

    /// <summary>The newest of <paramref name="compatible"/>, or <c>null</c>.</summary>
    /// <param name="compatible">Versions the server reports it can run.</param>
    /// <returns>The newest one.</returns>
    public static Version? Newest(IEnumerable<Version> compatible) =>
        compatible.OrderByDescending(v => v).FirstOrDefault();

    /// <summary>Builds the status from the installed version and the newest catalogue one.</summary>
    /// <param name="installed">Running version.</param>
    /// <param name="newest">Newest compatible catalogue version (<c>null</c> = unknown).</param>
    /// <param name="autoUpdate">The plugin's auto-update flag.</param>
    /// <param name="checkedAt">When the catalogue was read (<c>null</c> = never).</param>
    /// <param name="changelog">The newest version's text in the catalogue.</param>
    /// <returns>The status.</returns>
    public static UpdateStatus Status(Version installed, Version? newest, bool autoUpdate, DateTime? checkedAt, string? changelog = null) =>
        new(
            installed.ToString(),
            newest?.ToString(),
            newest is not null && newest > installed,
            autoUpdate,
            checkedAt?.ToUniversalTime().ToString("o", System.Globalization.CultureInfo.InvariantCulture),
            Notes(changelog));
}

/// <summary>
/// Reads this plugin's newest catalogue version and switches its automatic
/// updates on or off.
/// </summary>
/// <remarks>
/// <para>The catalogue is the plugin repositories the admin added, which
/// Jellyfin reads from their manifests (for Lumara, the public
/// <c>Lumara-Companion-Jellyfin</c> repository on GitHub). The plugin never
/// talks to GitHub itself, and only asks Jellyfin when a Lumara app asks it to,
/// which Lumara does only when someone presses "Check for updates" or turned on
/// automatic checks (CLAUDE.md §10a).</para>
/// <para>Automatic updates are Jellyfin's own feature: its "Update Plugins"
/// scheduled task (at start-up and daily) installs new versions of plugins
/// whose manifest (<c>meta.json</c>) says <c>autoUpdate</c> (it skips the others:
/// <c>InstallationManager.GetAvailablePluginUpdates</c>,
/// https://github.com/jellyfin/jellyfin/blob/master/Emby.Server.Implementations/Updates/InstallationManager.cs).
/// Jellyfin has no
/// API to change that flag, so the plugin changes its own manifest through
/// <see cref="IPluginManager.SaveManifest"/>. It never touches other plugins.</para>
/// </remarks>
public sealed class UpdateService : IDisposable
{
    private readonly IInstallationManager _installation;
    private readonly IPluginManager _plugins;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Version? _newest;
    private string? _changelog;
    private DateTime? _checkedAt;

    /// <summary>
    /// Initializes a new instance of the <see cref="UpdateService"/> class.
    /// </summary>
    /// <param name="installation">Jellyfin's catalogue and installer.</param>
    /// <param name="plugins">Jellyfin's plugin manager.</param>
    public UpdateService(IInstallationManager installation, IPluginManager plugins)
    {
        _installation = installation;
        _plugins = plugins;
    }

    private static Version Installed => typeof(Plugin).Assembly.GetName().Version ?? new Version(0, 0);

    private LocalPlugin? Self => _plugins.GetPlugin(Plugin.PluginId, Installed) ?? _plugins.GetPlugin(Plugin.PluginId);

    /// <summary>The current status, reading the catalogue when the cached answer is old.</summary>
    /// <param name="cancellationToken">Cancels the catalogue read.</param>
    /// <returns>The status.</returns>
    public async Task<UpdateStatus> GetAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var now = DateTime.UtcNow;
            if (_checkedAt is null || now - _checkedAt.Value > UpdateRules.CacheFor)
            {
                try
                {
                    var packages = await _installation.GetAvailablePackages(cancellationToken).ConfigureAwait(false);
                    var compatible = _installation.GetCompatibleVersions(packages, id: Plugin.PluginId).ToList();
                    _newest = UpdateRules.Newest(compatible.Select(i => i.Version));
                    _changelog = compatible.FirstOrDefault(i => i.Version == _newest)?.Changelog;
                    _checkedAt = now;
                }
                catch (Exception e) when (e is System.Net.Http.HttpRequestException or TaskCanceledException or InvalidOperationException)
                {
                    // Catalogue unreachable: report what's known; try again next time.
                }
            }

            return UpdateRules.Status(Installed, _newest, Self?.Manifest.AutoUpdate ?? false, _checkedAt, _changelog);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose() => _gate.Dispose();

    /// <summary>Turns Jellyfin's automatic updates of this plugin on or off.</summary>
    /// <param name="enabled">The new setting.</param>
    /// <returns><c>false</c> when the plugin's own manifest couldn't be found or saved.</returns>
    public bool SetAutoUpdate(bool enabled)
    {
        var self = Self;
        if (self is null)
        {
            return false;
        }

        self.Manifest.AutoUpdate = enabled;
        return _plugins.SaveManifest(self.Manifest, self.Path);
    }
}
