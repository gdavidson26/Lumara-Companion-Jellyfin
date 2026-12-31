// Lumara Companion for Jellyfin
// Copyright (C) 2026 Lumara
// Licensed under the GNU General Public License v3.0 (see LICENSE).

using System;
using Jellyfin.Database.Implementations.Entities;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;

namespace Jellyfin.Plugin.LumaraCompanion.Security;

/// <summary>
/// The one check for "may this person learn about this library item": every endpoint
/// that takes an item id from a client goes through it, so a title from a library the
/// person can't open (or above their parental limit) is answered exactly like an id
/// that doesn't exist (404), and nothing is stored against ids that aren't real items.
/// </summary>
/// <remarks>
/// <c>BaseItem.IsVisible(user)</c> checks only parental limits; <c>IsVisibleStandalone</c>
/// also checks access to the item's library. Using the first was a leak (fixed in
/// 2a2a729); keeping the rule here stops a new endpoint from getting it wrong again.
/// </remarks>
internal static class ItemAccess
{
    /// <summary>The item, when it exists and <paramref name="user"/> may see it.</summary>
    /// <param name="library">Jellyfin's library.</param>
    /// <param name="user">The signed-in person (<c>null</c> sees nothing).</param>
    /// <param name="itemId">Item id from the client.</param>
    /// <returns>The item, or <c>null</c>.</returns>
    public static BaseItem? Visible(ILibraryManager library, User? user, Guid itemId)
    {
        ArgumentNullException.ThrowIfNull(library);
        if (user is null || itemId == Guid.Empty)
        {
            return null;
        }

        var item = Find(library, itemId);
        return item is not null && item.IsVisibleStandalone(user) ? item : null;
    }

    /// <summary>The item, whoever asks: only for answers admins get.</summary>
    /// <remarks>
    /// Jellyfin 10.11 throws for a row whose type it doesn't know, such as its own
    /// placeholder row or an item left behind by a removed plugin ("Cannot
    /// deserialize unknown type"). Such a title can't be opened or played, so it
    /// counts as not there.
    /// </remarks>
    /// <param name="library">Jellyfin's library.</param>
    /// <param name="itemId">Item id.</param>
    /// <returns>The item, or <c>null</c>.</returns>
    public static BaseItem? Find(ILibraryManager library, Guid itemId)
    {
        ArgumentNullException.ThrowIfNull(library);
        try
        {
            return library.GetItemById(itemId);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }
}
