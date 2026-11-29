// Lumara Companion for Jellyfin
// Copyright (C) 2026 Lumara
// Licensed under the GNU General Public License v3.0 (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.LumaraCompanion.Integrations;
using MediaBrowser.Common.Api;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.LumaraCompanion.Api;

/// <summary>
/// Home rows from MDBList and TMDB lists. Admins set them up; everyone gets
/// them, matched to what they can see in their own libraries. The lists' links
/// are only shown to admins.
/// </summary>
[ApiController]
[Route("Lumara/ListRows")]
[Authorize]
public class LumaraListRowsController : ControllerBase
{
    private const string UserIdClaim = "Jellyfin-UserId";

    private readonly ListRowsService _lists;
    private readonly IntegrationService _integrations;
    private readonly IUserManager _users;

    /// <summary>
    /// Initializes a new instance of the <see cref="LumaraListRowsController"/> class.
    /// </summary>
    /// <param name="lists">The list rows service.</param>
    /// <param name="integrations">To check MDBList and TMDB are set up.</param>
    /// <param name="users">For the viewer.</param>
    public LumaraListRowsController(ListRowsService lists, IntegrationService integrations, IUserManager users)
    {
        _lists = lists;
        _integrations = integrations;
        _users = users;
    }

    private static IList<ListRowSetting> Rows => Plugin.Instance?.Configuration.ListRows ?? [];

    /// <summary>The rows (ids and titles), in the admin's order.</summary>
    /// <returns>The rows.</returns>
    [HttpGet]
    public ActionResult<IReadOnlyList<ListRowInfo>> Get()
    {
        // Rows change when an admin edits them; never serve a stale copy.
        Response.Headers.CacheControl = "no-store";
        return Rows.Select(r => new ListRowInfo(r.Id, r.Title)).ToList();
    }

    /// <summary>One row's titles from the viewer's libraries, in list order.</summary>
    /// <param name="id">Row id.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Item ids, or 404 for an unknown row.</returns>
    [HttpGet("{id:regex(^[[0-9a-f]]{{8}}$)}")]
    public async Task<ActionResult<IReadOnlyList<string>>> Items([FromRoute] string id, CancellationToken cancellationToken)
    {
        var viewerId = User.FindFirst(UserIdClaim)?.Value;
        var viewer = Guid.TryParse(viewerId, out var uid) ? _users.GetUserById(uid) : null;
        if (viewer is null)
        {
            return Unauthorized();
        }

        var row = Rows.FirstOrDefault(r => r.Id == id);
        if (row is null || ListRowsService.Parse(row.Link) is not { } source)
        {
            return NotFound();
        }

        return Ok(await _lists.ItemsForAsync(viewer, source, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>The rows with their links (admins only).</summary>
    /// <returns>The rows.</returns>
    [HttpGet("Settings")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult<IReadOnlyList<ListRowSetting>> GetSettings()
    {
        Response.Headers.CacheControl = "no-store";
        return Rows.ToList();
    }

    /// <summary>Replaces the rows (admins only).</summary>
    /// <param name="rows">All rows, in order.</param>
    /// <returns>The saved rows (new ones get ids), or 400 with the reason.</returns>
    [HttpPut("Settings")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult<IReadOnlyList<ListRowSetting>> PutSettings([FromBody] List<ListRowSetting> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (!ListRowsService.Validate(rows, out var error))
        {
            return BadRequest(error);
        }

        foreach (var kind in rows.Select(r => ListRowsService.Parse(r.Link)!.Kind).Distinct())
        {
            if (!_integrations.IsConfigured(kind))
            {
                return BadRequest(kind == IntegrationKind.MdbList
                    ? "Add an MDBList key in the plugin's settings first."
                    : "Add a TMDB key in the plugin's settings first.");
            }
        }

        var plugin = Plugin.Instance;
        if (plugin is null)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        }

        plugin.Configuration.ListRows.Clear();
        foreach (var r in rows)
        {
            plugin.Configuration.ListRows.Add(r);
        }

        plugin.SaveConfiguration();
        _lists.Clear();
        return rows;
    }
}
