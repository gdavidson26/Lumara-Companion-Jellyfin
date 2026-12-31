// Lumara Companion for Jellyfin
// Copyright (C) 2026 Lumara
// Licensed under the GNU General Public License v3.0 (see LICENSE).

using System;
using System.Text;
using Jellyfin.Plugin.LumaraCompanion.Server;
using Xunit;

namespace Jellyfin.Plugin.LumaraCompanion.Tests;

/// <summary>Pictures sent as text by Lumara's own settings screen.</summary>
public class BrandingUploadTests
{
    [Fact]
    public void TakesThePictureOut()
    {
        byte[] picture = [0x89, 0x50, 0x4E, 0x47, 1, 2, 3];
        var body = Encoding.UTF8.GetBytes($"{{\"Data\":\"{Convert.ToBase64String(picture)}\"}}");
        Assert.Equal(picture, BrandingService.FromJson(body));
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"Data\":5}")]
    [InlineData("{\"Data\":\"not base64!\"}")]
    [InlineData("{\"Data\":\"AAAA\"")]
    public void AnythingElseIsNoPicture(string body)
        => Assert.Empty(BrandingService.FromJson(Encoding.UTF8.GetBytes(body)));

    [Theory]
    [InlineData(BrandImage.Logo)]
    [InlineData(BrandImage.Banner)]
    public void TheBiggestPictureStillFits(BrandImage image)
    {
        var body = $"{{\"Data\":\"{Convert.ToBase64String(new byte[BrandingService.MaxBytes(image)])}\"}}";
        Assert.True(body.Length <= BrandingService.MaxJsonBytes(image));
    }
}
