// Lumara Companion for Jellyfin
// Copyright (C) 2026 Lumara
// Licensed under the GNU General Public License v3.0 (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.LumaraCompanion.Server;
using Jellyfin.Plugin.LumaraCompanion.UserData;
using MediaBrowser.Common.Api;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.LumaraCompanion.Api;

/// <summary>
/// "What's being watched in the household" for everyone, not just admins
/// (Jellyfin's own <c>/Sessions</c> is admin-only). Off until an admin turns it
/// on; each person can still hide their own viewing. Entries carry who and what,
/// never the device, app or IP address.
/// </summary>
[ApiController]
[Route("Lumara/Household")]
[Authorize]
public class LumaraHouseholdController : ControllerBase
{
    private const string UserIdClaim = "Jellyfin-UserId";

    private readonly ISessionManager _sessions;
    private readonly ILibraryManager _library;
    private readonly IUserManager _users;
    private readonly UserJsonStore<HouseholdPrefs> _prefs;

    /// <summary>
    /// Initializes a new instance of the <see cref="LumaraHouseholdController"/> class.
    /// </summary>
    /// <param name="sessions">Jellyfin's sessions.</param>
    /// <param name="library">For titles and visibility.</param>
    /// <param name="users">For the viewer.</param>
    /// <param name="prefs">Each person's sharing choice.</param>
    public LumaraHouseholdController(ISessionManager sessions, ILibraryManager library, IUserManager users, UserJsonStore<HouseholdPrefs> prefs)
    {
        _sessions = sessions;
        _library = library;
        _users = users;
        _prefs = prefs;
    }

    private static bool Enabled => Plugin.Instance?.Configuration.HouseholdNowPlaying ?? false;

    /// <summary>Who is watching what right now.</summary>
    /// <returns>The list, or 404 when the admin hasn't turned the feature on.</returns>
    [HttpGet]
    public ActionResult<IReadOnlyList<HouseholdEntry>> Get()
    {
        if (!Enabled)
        {
            return NotFound();
        }

        if (Viewer() is not { } viewer)
        {
            return Unauthorized();
        }

        Response.Headers.CacheControl = "no-store";
        var playing = _sessions.Sessions
            .Where(s => s.NowPlayingItem is not null)
            .Select(s => new PlayingSession(
                s.UserId,
                s.UserName ?? string.Empty,
                s.NowPlayingItem!.Id,
                s.PlayState?.IsPaused ?? false,
                s.PlayState?.PositionTicks,
                s.LastActivityDate))
            .ToList();
        return Ok(HouseholdRules.Select(viewer.Id, playing, id => _prefs.Read(id).Share, id =>
        {
            if (Security.ItemAccess.Visible(_library, viewer, id) is not { } item)
            {
                return null;
            }

            var series = item is Episode e ? e.Series : null;
            return new HouseholdTitle(item.Name ?? string.Empty, series?.Name, series?.Id, item.GetBaseItemKind().ToString(), item.RunTimeTicks);
        }));
    }

    /// <summary>The viewer's own sharing choice, and whether the feature is on.</summary>
    /// <returns>The choice.</returns>
    [HttpGet("Me")]
    public ActionResult<HouseholdMe> GetMe()
    {
        if (Viewer() is not { } viewer)
        {
            return Unauthorized();
        }

        return new HouseholdMe(Enabled, _prefs.Read(viewer.Id).Share);
    }

    /// <summary>Changes the viewer's own sharing choice.</summary>
    /// <param name="body">The choice.</param>
    /// <returns>The choice after the change.</returns>
    [HttpPut("Me")]
    public ActionResult<HouseholdMe> PutMe([FromBody] HouseholdShareRequest body)
    {
        ArgumentNullException.ThrowIfNull(body);
        if (Viewer() is not { } viewer)
        {
            return Unauthorized();
        }

        var doc = _prefs.Update(viewer.Id, p =>
        {
            var changed = p.Share != body.Share;
            p.Share = body.Share;
            return changed;
        });
        return new HouseholdMe(Enabled, doc.Share);
    }

    /// <summary>Turns the household view on or off for the whole server (admins only).</summary>
    /// <param name="body">The new setting.</param>
    /// <returns>204.</returns>
    [HttpPut("Settings")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public IActionResult PutSettings([FromBody] HouseholdSettingsRequest body)
    {
        ArgumentNullException.ThrowIfNull(body);
        var plugin = Plugin.Instance;
        if (plugin is null)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        }

        plugin.Configuration.HouseholdNowPlaying = body.Enabled;
        plugin.SaveConfiguration();
        return NoContent();
    }

    private Jellyfin.Database.Implementations.Entities.User? Viewer()
    {
        var id = User.FindFirst(UserIdClaim)?.Value;
        return Guid.TryParse(id, out var uid) ? _users.GetUserById(uid) : null;
    }
}

/// <summary>A person's household status.</summary>
/// <param name="Enabled">The admin has the household view on.</param>
/// <param name="Share">This person shares what they watch.</param>
public sealed record HouseholdMe(bool Enabled, bool Share);

/// <summary>Body of <c>PUT /Lumara/Household/Me</c>.</summary>
/// <param name="Share">Share what I watch.</param>
public sealed record HouseholdShareRequest(bool Share);

/// <summary>Body of <c>PUT /Lumara/Household/Settings</c>.</summary>
/// <param name="Enabled">Show the household view to everyone.</param>
public sealed record HouseholdSettingsRequest(bool Enabled);
