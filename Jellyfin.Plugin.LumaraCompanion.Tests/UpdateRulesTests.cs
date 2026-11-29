// Lumara Companion for Jellyfin
// Copyright (C) 2026 Lumara
// Licensed under the GNU General Public License v3.0 (see LICENSE).

using System;
using System.Reflection;
using Jellyfin.Plugin.LumaraCompanion.Api;
using Jellyfin.Plugin.LumaraCompanion.Server;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;
using Xunit;

namespace Jellyfin.Plugin.LumaraCompanion.Tests;

public class UpdateRulesTests
{
    [Fact]
    public void NewestPicksTheHighestVersion()
    {
        Assert.Equal(new Version(1, 0, 3, 12), UpdateRules.Newest(new[] { new Version(1, 0, 2, 12), new Version(1, 0, 3, 12), new Version(1, 0, 1, 12) }));
        Assert.Null(UpdateRules.Newest(Array.Empty<Version>()));
    }

    [Fact]
    public void UpdateAvailableOnlyWhenNewer()
    {
        var installed = new Version(1, 0, 2, 12);
        Assert.True(UpdateRules.Status(installed, new Version(1, 0, 3, 12), false, DateTime.UtcNow).UpdateAvailable);
        Assert.False(UpdateRules.Status(installed, installed, false, DateTime.UtcNow).UpdateAvailable);
        // A dev build newer than the catalogue isn't "out of date".
        Assert.False(UpdateRules.Status(new Version(1, 1, 0, 12), new Version(1, 0, 3, 12), false, DateTime.UtcNow).UpdateAvailable);
        // Catalogue unreadable: no claim either way.
        var unknown = UpdateRules.Status(installed, null, true, null);
        Assert.False(unknown.UpdateAvailable);
        Assert.Null(unknown.Latest);
        Assert.Null(unknown.CheckedUtc);
        Assert.True(unknown.AutoUpdate);
    }

    [Fact]
    public void CheckedTimeIsUtcIso8601()
    {
        var s = UpdateRules.Status(new Version(1, 0), null, false, new DateTime(2026, 11, 22, 10, 0, 0, DateTimeKind.Utc));
        Assert.Equal("2026-11-22T10:00:00.0000000Z", s.CheckedUtc);
    }

    [Fact]
    public void OnlyAdminsCanChangeAutoUpdate()
    {
        var type = typeof(LumaraUpdatesController);
        Assert.NotNull(type.GetCustomAttribute<AuthorizeAttribute>());
        var set = type.GetMethod(nameof(LumaraUpdatesController.SetAutoUpdate))!;
        Assert.Contains(set.GetCustomAttributes<AuthorizeAttribute>(), a => a.Policy == Policies.RequiresElevation);
        var get = type.GetMethod(nameof(LumaraUpdatesController.Get))!;
        Assert.DoesNotContain(get.GetCustomAttributes<AuthorizeAttribute>(), a => a.Policy == Policies.RequiresElevation);
        Assert.DoesNotContain(type.GetMethods(), m => m.GetCustomAttribute<AllowAnonymousAttribute>() is not null);
    }
}
