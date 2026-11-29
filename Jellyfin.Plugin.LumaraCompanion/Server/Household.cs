// Lumara Companion for Jellyfin
// Copyright (C) 2026 Lumara
// Licensed under the GNU General Public License v3.0 (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;

namespace Jellyfin.Plugin.LumaraCompanion.Server;

/// <summary>A person's own household setting.</summary>
public sealed class HouseholdPrefs
{
    /// <summary>
    /// Gets or sets a value indicating whether others in the household may see
    /// what this person is watching (when the admin has the feature on).
    /// </summary>
    public bool Share { get; set; } = true;
}

/// <summary>
/// Someone in the household watching something, as other people see it: who and
/// what, never the device, app or address.
/// </summary>
/// <param name="UserId">Jellyfin user id ("N" format), for the profile picture.</param>
/// <param name="UserName">Their name.</param>
/// <param name="ItemId">What they're watching ("N" format).</param>
/// <param name="Name">Its title (the episode's own name for episodes).</param>
/// <param name="SeriesName">The show, for episodes.</param>
/// <param name="SeriesId">The show's id, for episodes.</param>
/// <param name="Kind">Jellyfin item type ("Movie", "Episode", "Audio", ...).</param>
/// <param name="Paused">Playback is paused.</param>
/// <param name="PositionTicks">Where they are.</param>
/// <param name="RuntimeTicks">How long it is.</param>
public sealed record HouseholdEntry(
    string UserId,
    string UserName,
    string ItemId,
    string Name,
    string? SeriesName,
    string? SeriesId,
    string Kind,
    bool Paused,
    long? PositionTicks,
    long? RuntimeTicks);

/// <summary>One playing session, reduced to what the household view may use.</summary>
/// <param name="UserId">Who.</param>
/// <param name="UserName">Their name.</param>
/// <param name="ItemId">What's playing.</param>
/// <param name="Paused">Paused.</param>
/// <param name="PositionTicks">Position.</param>
/// <param name="LastActivity">Last activity, to pick the newest of a person's sessions.</param>
public sealed record PlayingSession(Guid UserId, string UserName, Guid ItemId, bool Paused, long? PositionTicks, DateTime LastActivity);

/// <summary>The title facts the household view shows for an item.</summary>
/// <param name="Name">Title.</param>
/// <param name="SeriesName">Show name for episodes.</param>
/// <param name="SeriesId">Show id for episodes.</param>
/// <param name="Kind">Item type.</param>
/// <param name="RuntimeTicks">Length.</param>
public sealed record HouseholdTitle(string Name, string? SeriesName, Guid? SeriesId, string Kind, long? RuntimeTicks);

/// <summary>
/// The rules for "what's being watched in the household". Pure, so they're
/// tested without a server.
/// </summary>
public static class HouseholdRules
{
    /// <summary>
    /// Who is watching what, for <paramref name="viewer"/>: the viewer's own
    /// sessions are left out (they know), so are people who turned sharing off,
    /// and titles the viewer isn't allowed to see (parental limits and library
    /// access hold here too, so nobody learns a title through this list). One
    /// entry per person: their most recent session.
    /// </summary>
    /// <param name="viewer">The person asking.</param>
    /// <param name="sessions">Sessions with something playing.</param>
    /// <param name="shares">Whether a person shares what they watch.</param>
    /// <param name="titleFor">The item's facts if the viewer may see it, else null.</param>
    /// <returns>The entries, by name.</returns>
    public static IReadOnlyList<HouseholdEntry> Select(
        Guid viewer,
        IEnumerable<PlayingSession> sessions,
        Func<Guid, bool> shares,
        Func<Guid, HouseholdTitle?> titleFor)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        ArgumentNullException.ThrowIfNull(shares);
        ArgumentNullException.ThrowIfNull(titleFor);
        var list = new List<HouseholdEntry>();
        foreach (var s in sessions
            .Where(s => s.UserId != Guid.Empty && s.UserId != viewer && s.ItemId != Guid.Empty)
            .GroupBy(s => s.UserId)
            .Select(g => g.OrderByDescending(s => s.LastActivity).First()))
        {
            if (!shares(s.UserId) || titleFor(s.ItemId) is not { } title)
            {
                continue;
            }

            list.Add(new HouseholdEntry(
                s.UserId.ToString("N"),
                s.UserName,
                s.ItemId.ToString("N"),
                title.Name,
                title.SeriesName,
                title.SeriesId?.ToString("N"),
                title.Kind,
                s.Paused,
                s.PositionTicks,
                title.RuntimeTicks));
        }

        return list.OrderBy(e => e.UserName, StringComparer.CurrentCultureIgnoreCase).ToList();
    }
}
