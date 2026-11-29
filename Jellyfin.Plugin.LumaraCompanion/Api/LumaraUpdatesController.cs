// Lumara Companion for Jellyfin
// Copyright (C) 2026 Lumara
// Licensed under the GNU General Public License v3.0 (see LICENSE).

using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.LumaraCompanion.Server;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.LumaraCompanion.Api;

/// <summary>
/// Updates to this plugin and Lumara Web: whether a newer version is in the
/// catalogue (any signed-in user may ask; it's public catalogue data) and
/// Jellyfin's automatic updating of the plugin (admins only).
/// </summary>
[ApiController]
[Route("Lumara/Updates")]
[Authorize]
public class LumaraUpdatesController : ControllerBase
{
    private readonly UpdateService _updates;

    /// <summary>
    /// Initializes a new instance of the <see cref="LumaraUpdatesController"/> class.
    /// </summary>
    /// <param name="updates">The update service.</param>
    public LumaraUpdatesController(UpdateService updates)
    {
        _updates = updates;
    }

    /// <summary>The installed and newest versions, and whether updates install automatically.</summary>
    /// <param name="cancellationToken">Cancels the catalogue read.</param>
    /// <returns>The status.</returns>
    [HttpGet]
    public async Task<ActionResult<UpdateStatus>> Get(CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        return await _updates.GetAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Turns automatic updates of this plugin on or off (admins only).</summary>
    /// <param name="body">The new setting.</param>
    /// <param name="cancellationToken">Cancels the status read afterwards.</param>
    /// <returns>The status after the change.</returns>
    [HttpPost("AutoUpdate")]
    [Authorize(Policy = Policies.RequiresElevation)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<ActionResult<UpdateStatus>> SetAutoUpdate(
        [FromBody] AutoUpdateRequest body,
        CancellationToken cancellationToken)
    {
        if (!_updates.SetAutoUpdate(body.Enabled))
        {
            return StatusCode(StatusCodes.Status500InternalServerError);
        }

        return await _updates.GetAsync(cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>Body of <c>POST /Lumara/Updates/AutoUpdate</c>.</summary>
/// <param name="Enabled">Install new versions automatically.</param>
public sealed record AutoUpdateRequest(bool Enabled);
