// Lumara Companion for Jellyfin
// Copyright (C) 2026 Lumara
// Licensed under the GNU General Public License v3.0 (see LICENSE).

using Jellyfin.Plugin.LumaraCompanion.Configuration;
using Jellyfin.Plugin.LumaraCompanion.Web;
using Xunit;

namespace Jellyfin.Plugin.LumaraCompanion.Tests;

public class WebModeDeciderTests
{
    [Theory]
    [InlineData("/web", "", "")]
    [InlineData("/web/", "", "")]
    [InlineData("/web/index.html", "", "")]
    [InlineData("/WEB/", "", "")]
    [InlineData("/jellyfin/web/", "jellyfin/", "/jellyfin")]
    [InlineData("/Jellyfin/web/index.html", "/jellyfin", "/jellyfin")]
    public void EntryPagesUnderTheConfiguredBaseMatch(string path, string baseUrl, string expectedBase)
    {
        Assert.True(WebModeDecider.IsEntryPage(path, baseUrl, out var basePath));
        Assert.Equal(expectedBase, basePath);
    }

    [Theory]
    [InlineData("/web/main.bundle.js", "")]
    [InlineData("/web/index.html.map", "")]
    [InlineData("/Items", "")]
    [InlineData("/other/web/", "")]
    [InlineData("/\"><script>alert(1)</script>/web/", "")]
    [InlineData("/web/", "/jellyfin")]
    [InlineData("/jellyfinx/web/", "/jellyfin")]
    public void AnythingElsePassesThrough(string path, string baseUrl)
    {
        Assert.False(WebModeDecider.IsEntryPage(path, baseUrl, out _));
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData("/", "")]
    [InlineData("jellyfin", "/jellyfin")]
    [InlineData("/jellyfin/", "/jellyfin")]
    public void BaseUrlIsNormalized(string? input, string expected)
    {
        Assert.Equal(expected, WebModeDecider.NormalizeBaseUrl(input));
    }

    [Theory]
    [InlineData(WebMode.Off)]
    [InlineData(WebMode.SideBySide)]
    [InlineData(WebMode.Replace)]
    public void MissingBundleAlwaysFallsBackToTheStandardApp(WebMode mode)
    {
        Assert.Equal(WebDecision.PassThrough, WebModeDecider.Decide(mode, true, false, false, false, null));
    }

    [Fact]
    public void OffNeverTouchesTheStandardApp()
    {
        Assert.Equal(WebDecision.PassThrough, WebModeDecider.Decide(WebMode.Off, true, true, false, false, "lumara"));
    }

    [Fact]
    public void SideBySideAddsTheOpenButtonOnlyWhenEnabled()
    {
        Assert.Equal(WebDecision.StockWithOpenButton, WebModeDecider.Decide(WebMode.SideBySide, true, true, false, false, null));
        Assert.Equal(WebDecision.PassThrough, WebModeDecider.Decide(WebMode.SideBySide, false, true, false, false, null));
    }

    [Fact]
    public void ReplaceServesLumaraByDefault()
    {
        Assert.Equal(WebDecision.ServeLumara, WebModeDecider.Decide(WebMode.Replace, true, true, false, false, null));
        Assert.Equal(WebDecision.ServeLumara, WebModeDecider.Decide(WebMode.Replace, true, true, false, false, "lumara"));
    }

    // ?stock=1 wins over a "lumara" cookie, so the fallback URL works no matter what.
    [Theory]
    [InlineData(true, null)]
    [InlineData(true, "lumara")]
    public void TheStandardAppIsAlwaysReachableInReplaceMode(bool stockQuery, string? cookie)
    {
        Assert.Equal(WebDecision.StockWithBackButton, WebModeDecider.Decide(WebMode.Replace, true, true, stockQuery, false, cookie));
        Assert.Equal(WebDecision.PassThrough, WebModeDecider.Decide(WebMode.Replace, false, true, stockQuery, false, cookie));
    }

    // The QR code on a TV asks for the standard app as a fallback for older
    // plugins (stock=1) and says what it's for (qc=1).
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void QuickConnectOpensInTheAppThisBrowserUses(bool showStockButton)
    {
        Assert.Equal(WebDecision.ServeLumara, WebModeDecider.Decide(WebMode.Replace, showStockButton, true, true, true, null));
        Assert.Equal(WebDecision.StockWithBackButton, WebModeDecider.Decide(WebMode.Replace, showStockButton, true, true, true, "stock"));
        Assert.Equal(WebDecision.PassThrough, WebModeDecider.Decide(WebMode.Off, showStockButton, true, true, true, null));
        Assert.Equal(WebDecision.PassThrough, WebModeDecider.Decide(WebMode.Replace, showStockButton, false, true, true, null));
    }

    // A browser switched to the standard app always keeps a way back to
    // Lumara, even with the button turned off (it used to be stuck there).
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheStockChoiceAlwaysOffersTheWayBack(bool showStockButton)
    {
        Assert.Equal(WebDecision.StockWithBackButton, WebModeDecider.Decide(WebMode.Replace, showStockButton, true, false, false, "stock"));
        Assert.Equal(WebDecision.StockWithBackButton, WebModeDecider.Decide(WebMode.Replace, showStockButton, true, true, false, "stock"));
    }
}
