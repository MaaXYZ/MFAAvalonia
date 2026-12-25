using MFAAvalonia.Extensions.MaaFW;
using MFAAvalonia.Helper.ValueType;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Xunit;

namespace MFAAvalonia.OptionDefaults.Tests;

public class TaskRunSelectionTests
{
    private static DragItemViewModel Row(string name)
    {
        var row = (DragItemViewModel)RuntimeHelpers.GetUninitializedObject(typeof(DragItemViewModel));
        row.InterfaceItem = new MaaInterface.MaaInterfaceTask { Name = name, Entry = name };
        return row;
    }

    [Fact]
    public void RebindPreservesOccurrencesAndRequestOrderWithoutFallingBackToAnotherRow()
    {
        var first = Row("A");
        var second = Row("A");
        var resource = Row("A");
        resource.IsResourceOptionItem = true;
        var removed = Row("A");
        var other = Row("a");
        var freshFirst = Row("A");
        var freshSecond = Row("A");
        var freshOther = Row("a");
        var result = TaskRunSelection.Rebind([resource, first, other, second, removed],
            [freshOther, freshFirst, resource, freshSecond], [second, removed, first, other, second, resource, Row("A")]);
        Assert.Equal(new[] { freshSecond, freshFirst, freshOther, freshSecond }, result);
    }

    [Fact]
    public void ResumeUsesInclusiveCutoffAndKeepsUnfinishedRowsInOrder()
    {
        var now = DateTimeOffset.UnixEpoch;
        var recent = Row("A");
        recent.RunState = TaskRunState.Succeeded;
        recent.RunCompletedAt = now.AddHours(-12);
        var expired = Row("A");
        expired.RunState = TaskRunState.Succeeded;
        expired.RunCompletedAt = now.AddHours(-12).AddTicks(-1);
        var failed = Row("B");
        failed.RunState = TaskRunState.Failed;
        failed.RunCompletedAt = now;
        var missingTime = Row("C");
        missingTime.RunState = TaskRunState.Succeeded;
        var (pending, completed) = TaskRunSelection.Resume([expired, recent, failed, missingTime], now);
        Assert.Equal(new[] { expired, failed, missingTime }, pending);
        Assert.Same(recent, Assert.Single(completed));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UniformQueueStartsANewCycle(bool succeeded)
    {
        var row = Row("A");
        if (succeeded) row.RunState = TaskRunState.Succeeded;
        row.RunCompletedAt = DateTimeOffset.UnixEpoch;
        var tasks = new List<DragItemViewModel> { row };
        var (pending, completed) = TaskRunSelection.Resume(tasks, DateTimeOffset.UnixEpoch);
        Assert.Same(tasks, pending);
        Assert.Empty(completed);
    }
}
