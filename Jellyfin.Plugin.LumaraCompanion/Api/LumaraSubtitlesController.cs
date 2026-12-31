// Lumara Companion for Jellyfin
// Copyright (C) 2026 Lumara
// Licensed under the GNU General Public License v3.0 (see LICENSE).

using System;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.LumaraCompanion.Integrations.Arr;
using MediaBrowser.Common.Api;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.LumaraCompanion.Api;

/// <summary>
/// Finding subtitles through Bazarr while watching, under <c>/Lumara/Subtitles</c>.
/// </summary>
/// <remarks>
/// Needs the same permission as Jellyfin's own subtitle search ("Allow subtitle
/// management" on the account), and only answers for titles the person can see.
/// Without Bazarr every answer is a 404, which apps read as "not available".
/// </remarks>
[ApiController]
[Route("Lumara/Subtitles")]
[Authorize(Policy = Policies.SubtitleManagement)]
public class LumaraSubtitlesController : ControllerBase
{
    private const string UserIdClaim = "Jellyfin-UserId";

    private readonly BazarrSubtitles _bazarr;
    private readonly IUserManager _users;
    private readonly ILibraryManager _library;

    /// <summary>
    /// Initializes a new instance of the <see cref="LumaraSubtitlesController"/> class.
    /// </summary>
    /// <param name="bazarr">Bazarr's subtitle search.</param>
    /// <param name="users">Jellyfin users.</param>
    /// <param name="library">Jellyfin library.</param>
    public LumaraSubtitlesController(BazarrSubtitles bazarr, IUserManager users, ILibraryManager library)
    {
        _bazarr = bazarr;
        _users = users;
        _library = library;
    }

    /// <summary>What Bazarr's providers have for a film or episode. Asked again while it's searching.</summary>
    /// <param name="itemId">Jellyfin item id.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The results, or that it's still searching.</returns>
    [HttpGet("{itemId:guid}")]
    public async Task<ActionResult<SubtitleSearch>> Search([FromRoute] Guid itemId, CancellationToken cancellationToken) =>
        Visible(itemId) is { } item
            ? await _bazarr.SearchAsync(item, cancellationToken).ConfigureAwait(false)
            : NotFound();

    /// <summary>Has Bazarr download one of the results.</summary>
    /// <param name="itemId">Jellyfin item id.</param>
    /// <param name="hitId">The result's id.</param>
    /// <returns>That it's working on it, or 404 when the result is gone.</returns>
    [HttpPost("{itemId:guid}/{hitId:guid}")]
    public ActionResult<SubtitleFetch> Download([FromRoute] Guid itemId, [FromRoute] Guid hitId) =>
        Visible(itemId) is { } item && _bazarr.Start(item, hitId.ToString("N"))
            ? new SubtitleFetch("working")
            : NotFound();

    /// <summary>How a download is going.</summary>
    /// <param name="itemId">Jellyfin item id.</param>
    /// <param name="hitId">The result's id.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>"working", "done" or "failed".</returns>
    [HttpGet("{itemId:guid}/{hitId:guid}")]
    public async Task<ActionResult<SubtitleFetch>> State([FromRoute] Guid itemId, [FromRoute] Guid hitId, CancellationToken cancellationToken) =>
        Visible(itemId) is { } item && await _bazarr.StateAsync(item, hitId.ToString("N"), cancellationToken).ConfigureAwait(false) is { } state
            ? state
            : NotFound();

    private BaseItem? Visible(Guid itemId)
    {
        if (!_bazarr.Available || !Guid.TryParse(User.FindFirst(UserIdClaim)?.Value, out var userId) || userId == Guid.Empty)
        {
            return null;
        }

        return Security.ItemAccess.Visible(_library, _users.GetUserById(userId), itemId);
    }
}
