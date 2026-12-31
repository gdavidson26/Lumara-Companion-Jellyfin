// Lumara Companion for Jellyfin
// Copyright (C) 2026 Lumara
// Licensed under the GNU General Public License v3.0 (see LICENSE).

using System;
using System.IO;
using Jellyfin.Plugin.LumaraCompanion.Web;
using Xunit;

namespace Jellyfin.Plugin.LumaraCompanion.Tests;

public class PluginPageTests
{
    [Theory]
    [InlineData("", "<base href=\"/web/\">", "src=\"/Lumara/PluginPage.js\"")]
    [InlineData("/jellyfin", "<base href=\"/jellyfin/web/\">", "src=\"/jellyfin/Lumara/PluginPage.js\"")]
    public void AddressesFollowTheServersBasePath(string basePath, string expectedBase, string expectedScript)
    {
        var html = PluginPageFiles.Html(basePath);
        Assert.Contains(expectedBase, html, StringComparison.Ordinal);
        Assert.Contains(expectedScript, html, StringComparison.Ordinal);
        Assert.DoesNotContain("{BASE}", html, StringComparison.Ordinal);
    }

    [Fact]
    public void ABasePathCantAddMarkup()
    {
        Assert.DoesNotContain("<script>alert", PluginPageFiles.Html("/x\"><script>alert(1)</script>"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("plugin-page.js")]
    [InlineData("plugin-page.css")]
    public void ItsFilesShipInsideThePlugin(string name)
    {
        using var reader = new StreamReader(PluginPageFiles.Open(name));
        Assert.Contains("Lumara Companion for Jellyfin", reader.ReadToEnd(), StringComparison.Ordinal);
    }

    [Fact]
    public void OnlyThisServerCanFrameOrFeedThePage()
    {
        Assert.Contains("frame-ancestors 'self'", PluginPageFiles.Csp, StringComparison.Ordinal);
        Assert.Contains("connect-src 'self'", PluginPageFiles.Csp, StringComparison.Ordinal);
        Assert.Contains("script-src 'self' 'unsafe-inline';", PluginPageFiles.Csp, StringComparison.Ordinal);
    }
}
