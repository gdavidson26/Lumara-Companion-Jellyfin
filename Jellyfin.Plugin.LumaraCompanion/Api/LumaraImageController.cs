// Lumara Companion for Jellyfin
// Copyright (C) 2026 Lumara
// Licensed under the GNU General Public License v3.0 (see LICENSE).

using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.LumaraCompanion.Integrations;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.LumaraCompanion.Api;

/// <summary>
/// Serves posters for titles that aren't in the library (TMDB, the *arrs, Shoko)
/// through this server, so Lumara apps never contact those services themselves.
/// Anonymous like Jellyfin's own image routes (an img element can't send the
/// session header); only addresses the plugin signed are served (see
/// <see cref="ImageSigner"/>).
/// </summary>
[ApiController]
[Route("Lumara/Img")]
public class LumaraImageController : ControllerBase
{
    private const int MaxCached = 400;
    private const int MaxBytes = 2 * 1024 * 1024;
    private static readonly ConcurrentDictionary<string, (byte[] Bytes, string Type)> Cache = new();

    private readonly ImageSigner _signer;
    private readonly ServiceClient _client;

    /// <summary>
    /// Initializes a new instance of the <see cref="LumaraImageController"/> class.
    /// </summary>
    /// <param name="signer">Checks signatures.</param>
    /// <param name="client">Fetches from the services.</param>
    public LumaraImageController(ImageSigner signer, ServiceClient client)
    {
        _signer = signer;
        _client = client;
    }

    /// <summary>
    /// Signs provider image addresses for the Identify dialog. Jellyfin's
    /// <c>/Items/RemoteSearch/*</c> results point at TMDB and TheTVDB directly,
    /// and Lumara apps never load anything from a third-party host; this turns
    /// each address into one served by <see cref="Get"/>. Admins only (Identify
    /// is an admin action), at most 50 per call; unknown hosts come back null.
    /// </summary>
    /// <param name="request">The addresses, in the order the results came.</param>
    /// <returns>Signed relative addresses, same order, <c>null</c> where refused.</returns>
    [HttpPost("Sign")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult<SignedImages> Sign([FromBody] SignImagesRequest request)
    {
        var urls = request?.Urls ?? new List<string?>();
        if (urls.Count > 50)
        {
            return BadRequest();
        }

        return new SignedImages { Images = urls.Select(u => _signer.Remote(u)).ToList() };
    }

    /// <summary>
    /// One image.
    /// </summary>
    /// <param name="source">"tmdb", "tvdb", "radarr", "sonarr", "lidarr" or "shoko".</param>
    /// <param name="p">Path at the source.</param>
    /// <param name="s">Signature.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The image, 404 for an unsigned or missing one.</returns>
    [HttpGet("{source}")]
    [AllowAnonymous]
    public async Task<IActionResult> Get([FromRoute] string source, [FromQuery] string p, [FromQuery] string s, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(p) || !_signer.Verify(source, p, s))
        {
            return NotFound();
        }

        var key = source + "\n" + p;
        if (!Cache.TryGetValue(key, out var hit))
        {
            var fetched = source switch
            {
                "tmdb" => await _client.GetBytesAsync(null, "https://image.tmdb.org/t/p" + p, cancellationToken).ConfigureAwait(false),
                "tvdb" => await _client.GetBytesAsync(null, "https://artworks.thetvdb.com" + p, cancellationToken).ConfigureAwait(false),
                "radarr" => await _client.GetBytesAsync(IntegrationKind.Radarr, p, cancellationToken).ConfigureAwait(false),
                "sonarr" => await _client.GetBytesAsync(IntegrationKind.Sonarr, p, cancellationToken).ConfigureAwait(false),
                "lidarr" => await _client.GetBytesAsync(IntegrationKind.Lidarr, p, cancellationToken).ConfigureAwait(false),
                "shoko" => await _client.GetBytesAsync(IntegrationKind.Shoko, p, cancellationToken).ConfigureAwait(false),
                _ => null,
            };
            if (fetched is not { } f || f.Bytes.Length > MaxBytes)
            {
                return NotFound();
            }

            hit = f;
            if (Cache.Count >= MaxCached)
            {
                Cache.Clear();
            }

            Cache[key] = hit;
        }

        // Signed addresses change on restart, so a day of browser caching is safe.
        Response.Headers.CacheControl = "public, max-age=86400";
        Response.Headers.XContentTypeOptions = "nosniff";
        return File(hit.Bytes, hit.Type);
    }
}

/// <summary>Body of <c>POST /Lumara/Img/Sign</c>.</summary>
public sealed class SignImagesRequest
{
    /// <summary>Gets or sets the provider image addresses.</summary>
    public List<string?> Urls { get; set; } = new();
}

/// <summary>Answer of <c>POST /Lumara/Img/Sign</c>.</summary>
public sealed class SignedImages
{
    /// <summary>Gets or sets the signed addresses, <c>null</c> where refused.</summary>
    public List<string?> Images { get; set; } = new();
}
