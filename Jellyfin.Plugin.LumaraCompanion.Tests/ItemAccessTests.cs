// Lumara Companion for Jellyfin
// Copyright (C) 2026 Lumara
// Licensed under the GNU General Public License v3.0 (see LICENSE).

using System;
using System.Collections.Generic;
using System.Reflection;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.LumaraCompanion.Security;
using MediaBrowser.Controller.Library;
using Xunit;

namespace Jellyfin.Plugin.LumaraCompanion.Tests;

/// <summary>
/// The guards of <see cref="ItemAccess"/>. Whether a real item is visible to a person
/// (library access and parental limits) needs a running server; the compatibility
/// suite checks that on Jellyfin 10.11 and 12.
/// </summary>
public class ItemAccessTests
{
    [Fact]
    public void NobodySignedInSeesNothingAndTheLibraryIsNotAsked()
    {
        var library = FakeLibrary.Create(out var calls);
        Assert.Null(ItemAccess.Visible(library, null, Guid.NewGuid()));
        Assert.Empty(calls);
    }

    [Fact]
    public void AnEmptyIdIsNotLookedUp()
    {
        var library = FakeLibrary.Create(out var calls);
        Assert.Null(ItemAccess.Visible(library, new User("kid", "x", "y"), Guid.Empty));
        Assert.Empty(calls);
    }

    [Fact]
    public void AnIdThatIsNotAnItemIsTreatedAsHidden()
    {
        var library = FakeLibrary.Create(out var calls);
        var id = Guid.NewGuid();
        Assert.Null(ItemAccess.Visible(library, new User("kid", "x", "y"), id));
        Assert.Equal([id], calls);
    }

    [Fact]
    public void ARowJellyfinCannotReadCountsAsMissing()
    {
        var library = FakeLibrary.Create(out var calls);
        var id = FakeLibrary.Unreadable;
        Assert.Null(ItemAccess.Find(library, id));
        Assert.Null(ItemAccess.Visible(library, new User("kid", "x", "y"), id));
        Assert.Equal([id, id], calls);
    }

    /// <summary>An <see cref="ILibraryManager"/> that knows no items and records lookups.</summary>
    public class FakeLibrary : DispatchProxy
    {
        private List<Guid> _calls = [];

        /// <summary>Jellyfin 10.11 throws for this one: its placeholder row.</summary>
        public static Guid Unreadable { get; } = new("00000000-0000-0000-0000-000000000001");

        public static ILibraryManager Create(out List<Guid> calls)
        {
            var proxy = Create<ILibraryManager, FakeLibrary>();
            calls = ((FakeLibrary)(object)proxy)._calls;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == nameof(ILibraryManager.GetItemById) && args is [Guid id, ..])
            {
                _calls.Add(id);
                return id == Unreadable ? throw new InvalidOperationException("Cannot deserialize unknown type.") : null;
            }

            throw new NotSupportedException(targetMethod?.Name);
        }
    }
}
