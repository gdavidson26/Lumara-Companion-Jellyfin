// Lumara Companion for Jellyfin
// Copyright (C) 2026 Lumara
// Licensed under the GNU General Public License v3.0 (see LICENSE).

using System;
using System.IO;
using System.Net;
using System.Reflection;

namespace Jellyfin.Plugin.LumaraCompanion.Web;

/// <summary>
/// The page that shows other plugins' settings inside Lumara Web, with its script
/// and styles. They're part of this GPL plugin (embedded in it), not of Lumara Web:
/// they stand in for Jellyfin's web app, which is what plugin pages are written for.
/// </summary>
public static class PluginPageFiles
{
    /// <summary>
    /// Content-Security-Policy of that page. Plugin pages carry inline scripts and
    /// styles, so those are allowed here (and only here: Lumara Web's own policy
    /// stays strict). Scripts, requests and forms still can't reach any other
    /// host, and only a page of this server can hold it in a frame.
    /// </summary>
    public const string Csp = "default-src 'self'; script-src 'self' 'unsafe-inline'; style-src 'self' 'unsafe-inline'; img-src 'self' data: blob: https:; font-src 'self' data:; connect-src 'self'; frame-src 'self'; object-src 'none'; base-uri 'self'; frame-ancestors 'self'; form-action 'self'";

    /// <summary>The page itself, for a server living under <paramref name="basePath"/>.</summary>
    /// <param name="basePath">The server's base path ("" or "/jellyfin").</param>
    /// <returns>HTML.</returns>
    public static string Html(string basePath)
    {
        using var stream = Open("plugin-page.html");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Replace("{BASE}", WebUtility.HtmlEncode(basePath), StringComparison.Ordinal);
    }

    /// <summary>One of the page's files.</summary>
    /// <param name="name">File name in the Web folder.</param>
    /// <returns>Its content. Dispose it.</returns>
    public static Stream Open(string name) =>
        Assembly.GetExecutingAssembly().GetManifestResourceStream(typeof(Plugin).Namespace + ".Web." + name)
            ?? throw new FileNotFoundException("Not part of this build: " + name);
}
