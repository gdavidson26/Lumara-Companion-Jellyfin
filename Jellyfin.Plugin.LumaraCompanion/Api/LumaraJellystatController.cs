// Lumara Companion for Jellyfin
// Copyright (C) 2026 Lumara
// Licensed under the GNU General Public License v3.0 (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.LumaraCompanion.Integrations.Jellystat;
using Jellyfin.Plugin.LumaraCompanion.Security;
using MediaBrowser.Common.Api;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.LumaraCompanion.Api;

/// <summary>
/// Jellystat's viewing statistics for the Server screen. Admins only: they say
/// who watches what, and how much.
/// </summary>
[ApiController]
[Route("Lumara/Jellystat")]
[Authorize(Policy = Policies.RequiresElevation)]
public class LumaraJellystatController : ControllerBase
{
    private readonly JellystatService _jellystat;
    private readonly ISessionManager _sessions;
    private readonly ILibraryManager _library;

    /// <summary>
    /// Initializes a new instance of the <see cref="LumaraJellystatController"/> class.
    /// </summary>
    /// <param name="jellystat">Jellystat.</param>
    /// <param name="sessions">What's playing now.</param>
    /// <param name="library">Which titles still exist.</param>
    public LumaraJellystatController(JellystatService jellystat, ISessionManager sessions, ILibraryManager library)
    {
        _jellystat = jellystat;
        _sessions = sessions;
        _library = library;
    }

    /// <summary>
    /// Statistics about the people and titles in the sessions playing now. The
    /// sessions come from Jellyfin itself, so there's nothing to pass in.
    /// </summary>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The statistics.</returns>
    [HttpGet("NowPlaying")]
    public async Task<ActionResult<JellystatNow>> NowPlaying(CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        var playing = _sessions.Sessions
            .Where(s => s.NowPlayingItem is not null && s.UserId != Guid.Empty)
            .Select(s => new WatchedNow(s.Id, s.UserId, s.NowPlayingItem!.SeriesId ?? s.NowPlayingItem.Id))
            .ToList();
        return await _jellystat.NowPlayingAsync(playing, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The server's viewing over the last 7, 30 or 90 days.</summary>
    /// <param name="days">Period length.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The overview.</returns>
    [HttpGet("Overview")]
    public async Task<ActionResult<JellystatOverview>> Overview([FromQuery] int days, CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        var overview = await _jellystat.OverviewAsync(days, cancellationToken).ConfigureAwait(false);
        return overview with { Movies = InLibrary(overview.Movies), Series = InLibrary(overview.Series) };
    }

    // Jellystat remembers titles that were deleted since. They stay on the list
    // without an id, so an app doesn't offer a page that isn't there.
    private List<RankedItem> InLibrary(IReadOnlyList<RankedItem> list) =>
        list.Select(r => Guid.TryParse(r.Id, out var id) && ItemAccess.Find(_library, id) is not null ? r : r with { Id = string.Empty })
            .ToList();
}
