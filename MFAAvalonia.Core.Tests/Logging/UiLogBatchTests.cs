using System;
using System.Collections.Generic;
using System.Linq;
using MFAAvalonia.Helper;
using Xunit;

namespace MFAAvalonia.Core.Tests;

public class UiLogBatchTests
{
    [Fact]
    public void BurstYieldsBetweenBatchesAndRestartsAfterIdle()
    {
        var posts = new Queue<Action>();
        var seen = new List<int>();
        var logs = new UiLogBatch<int>(posts.Enqueue, batch =>
        {
            Assert.InRange(batch.Count, 1, 32);
            seen.AddRange(batch);
        });
        for (int i = 0; i < 100; i++) logs.Enqueue(i);
        for (int i = 0; i < 4; i++)
        {
            Assert.Single(posts);
            posts.Dequeue()();
        }
        Assert.Empty(posts);
        logs.Enqueue(100);
        posts.Dequeue()();
        Assert.Equal(Enumerable.Range(0, 101), seen);
    }

    [Fact]
    public void ReentrantEntrySurvivesConsumerFailure()
    {
        var posts = new Queue<Action>();
        UiLogBatch<int> logs = null!;
        logs = new(posts.Enqueue, batch =>
        {
            if (Assert.Single(batch) == 2) return;
            logs.Enqueue(2);
            throw new InvalidOperationException();
        });
        logs.Enqueue(1);
        Assert.Throws<InvalidOperationException>(posts.Dequeue());
        posts.Dequeue()();
        Assert.Empty(posts);
    }
}
