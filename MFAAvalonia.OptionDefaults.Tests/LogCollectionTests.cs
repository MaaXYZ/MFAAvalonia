using System;
using System.Collections.Specialized;
using MFAAvalonia.Helper;
using Xunit;

namespace MFAAvalonia.OptionDefaults.Tests;

public sealed class LogCollectionTests
{
    [Fact]
    public void RefreshPublishesOnlyTheFinalCollectionAndReleasesOldItemsOnce()
    {
        var old = new Item();
        var next = new Item();
        var logs = new DisposableObservableCollection<Item> { old };
        var notifications = 0;
        logs.CollectionChanged += (_, change) =>
        {
            Assert.Equal(NotifyCollectionChangedAction.Reset, change.Action);
            Assert.Same(next, Assert.Single(logs));
            Assert.Equal(1, old.Disposals);
            notifications++;
        };

        logs.ReplaceWithNewItems([next]);

        Assert.Equal(1, notifications);
        Assert.Equal(0, next.Disposals);
    }

    private sealed class Item : IDisposable
    {
        public int Disposals { get; private set; }
        public void Dispose() => Disposals++;
    }
}
