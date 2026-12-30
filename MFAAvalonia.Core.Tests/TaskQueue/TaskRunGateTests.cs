using System;
using MFAAvalonia.Extensions.MaaFW;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace MFAAvalonia.Core.Tests
{
    public class TaskRunGateTests
    {
        [Fact]
        public void RestartCallbackRunsOnceAfterOwnerHasLeft()
        {
            var gate = new TaskRunGate();
            Assert.True(gate.TryBegin(out var first));
            long next = 0;
            Assert.True(gate.TryAfterRun(first, () => Assert.True(gate.TryBegin(out next))));
            Assert.False(gate.TryEnd(first + 1));
            Assert.Equal(0, next);
            Assert.True(gate.TryEnd(first));
            Assert.True(gate.IsCurrent(next));
            Assert.False(gate.TryAfterRun(first, () => throw new Exception()));
            Assert.False(gate.TryEnd(first));
            Assert.True(gate.TryEnd(next));
        }

        [Fact]
        public void OnlyOneRunOwnsTheGate()
        {
            var gate = new TaskRunGate();

            Assert.True(gate.TryBegin(out var first));
            Assert.False(gate.TryBegin(out var second));

            Assert.True(gate.IsActive);
            Assert.Equal(first, gate.ActiveRunId);
            Assert.True(gate.IsCurrent(first));
            Assert.False(gate.IsCurrent(second));
        }

        [Fact]
        public void OnlyTheOwnerCanRelease()
        {
            var gate = new TaskRunGate();
            gate.TryBegin(out var runId);
            Assert.False(gate.TryBegin(out var other));

            Assert.False(gate.TryEnd(other));
            Assert.False(gate.TryEnd(0));
            Assert.True(gate.IsActive);

            Assert.True(gate.TryEnd(runId));
            Assert.False(gate.IsActive);
        }

        // 回归：停止后任务链卡死，运行态被强制释放并重新启动后，
        // 旧链路事后收尾不能把新一轮的运行态清掉。
        [Fact]
        public void StaleEndAfterForcedReleaseKeepsTheNewRun()
        {
            var gate = new TaskRunGate();
            gate.TryBegin(out var stuckRun);

            Assert.True(gate.TryEnd(stuckRun));
            Assert.False(gate.IsCurrent(stuckRun));
            Assert.True(gate.TryBegin(out var newRun));
            Assert.NotEqual(stuckRun, newRun);

            Assert.False(gate.TryEnd(stuckRun));
            Assert.True(gate.IsActive);
            Assert.Equal(newRun, gate.ActiveRunId);
        }

        [Fact]
        public void ReleasedGateHandsOutAFreshRunId()
        {
            var gate = new TaskRunGate();
            gate.TryBegin(out var first);
            gate.TryEnd(first);

            gate.TryBegin(out var second);

            Assert.NotEqual(first, second);
        }

        [Fact]
        public async Task ConcurrentBeginHasExactlyOneWinner()
        {
            var gate = new TaskRunGate();
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var results = new List<bool>();
            var tasks = Enumerable.Range(0, 16).Select(index => Task.Run(() =>
            {
                start.Task.Wait();
                var won = gate.TryBegin(out var runId);
                Assert.True(runId > 0);
                lock (results)
                    results.Add(won);
            })).ToArray();
            start.SetResult();
            await Task.WhenAll(tasks);

            Assert.Single(results, won => won);
        }
        [Fact]
        public void DeferredRestartOwnsGateUntilCallbackHandoffRuns()
        {
            var gate = new TaskRunGate();
            Assert.True(gate.TryBegin(out var first));
            TaskRunGate.RunHandoff? handoff = null;
            Assert.True(gate.TryAfterRunDeferred(first, callback => { handoff = callback; }));
            Assert.True(gate.TryEnd(first));

            Assert.False(gate.TryBegin(out _));
            long next = 0;
            handoff!(() => { Assert.True(gate.TryBegin(out next)); });
            Assert.True(gate.IsCurrent(next));
            Assert.False(gate.TryBegin(out _));
            Assert.True(gate.TryEnd(next));
        }

    }
}
