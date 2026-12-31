// Lumara Companion for Jellyfin
// Copyright (C) 2026 Lumara
// Licensed under the GNU General Public License v3.0 (see LICENSE).

using Jellyfin.Plugin.LumaraCompanion.Web;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller.Configuration;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.LumaraCompanion.Api;

/// <summary>
/// Serves the page Lumara Web shows other plugins' settings in.
/// </summary>
/// <remarks>
/// Anonymous, like Jellyfin's own <c>/web/ConfigurationPage</c>: a frame can't send
/// a sign-in header, and nothing here is private. The page does nothing until
/// Lumara hands it the admin's sign-in, and every setting it then reads or saves
/// goes through Jellyfin's own admin-only endpoints.
/// </remarks>
[ApiController]
[Route("Lumara")]
[AllowAnonymous]
public class LumaraPluginPageController : ControllerBase
{
    private readonly IServerConfigurationManager _serverConfig;

    /// <summary>
    /// Initializes a new instance of the <see cref="LumaraPluginPageController"/> class.
    /// </summary>
    /// <param name="serverConfig">For the server's base path.</param>
    public LumaraPluginPageController(IServerConfigurationManager serverConfig)
    {
        _serverConfig = serverConfig;
    }

    /// <summary>The page.</summary>
    /// <returns>HTML.</returns>
    [HttpGet("PluginPage")]
    public IActionResult Page()
    {
        Response.Headers.ContentSecurityPolicy = PluginPageFiles.Csp;
        Response.Headers["Referrer-Policy"] = "no-referrer";
        Common();
        // The configured base path, never text from the request (see WebModeMiddleware).
        var basePath = WebModeDecider.NormalizeBaseUrl(_serverConfig.GetNetworkConfiguration().BaseUrl);
        return Content(PluginPageFiles.Html(basePath), "text/html; charset=utf-8");
    }

    /// <summary>Its script.</summary>
    /// <returns>JavaScript.</returns>
    [HttpGet("PluginPage.js")]
    public IActionResult Script()
    {
        Common();
        return File(PluginPageFiles.Open("plugin-page.js"), "text/javascript; charset=utf-8");
    }

    /// <summary>Its styles.</summary>
    /// <returns>CSS.</returns>
    [HttpGet("PluginPage.css")]
    public IActionResult Styles()
    {
        Common();
        return File(PluginPageFiles.Open("plugin-page.css"), "text/css; charset=utf-8");
    }

    private void Common()
    {
        // Checked again on every visit, so a plugin update shows at once.
        Response.Headers.CacheControl = "no-cache";
        Response.Headers.XContentTypeOptions = "nosniff";
    }
}
