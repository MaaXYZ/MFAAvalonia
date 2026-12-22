using MFAAvalonia.Extensions.MaaFW;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace MFAAvalonia.Core.Tests
{
    public class SingleFlightTests
    {
        // 回归：开机时多个实例并发做 ADB 设备发现，只应产生一次真实调用。
        [Fact]
        public async Task ConcurrentCallersShareOneExecution()
        {
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            var executions = 0;
            int Factory()
            {
                Interlocked.Increment(ref executions);
                entered.TrySetResult();
                return release.Task.Result;
            }
            var flight = new SingleFlight<int>();

            // 每个调用者只负责拿到句柄；工厂在 release 之前一直阻塞，拿句柄本身不应等待工厂。
            // 注意用块体 lambda：表达式体会把内层任务交给 Task.Run 展开，反而等到工厂结束。
            var handles = new Task<int>[8];
            var callers = Enumerable.Range(0, handles.Length)
                .Select(i => Task.Run(() => { handles[i] = flight.GetOrStart(Factory); })).ToArray();
            await Task.WhenAll(callers);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal(1, executions);
            Assert.Single(handles.Distinct());
            release.SetResult(42);
            Assert.Equal(42, await handles[0]);
        }

        // 回归：原生调用卡死时，等待者超时离开，不会堆积新的调用，也不会被拖死。
        [Fact]
        public async Task HungFactoryTimesOutWaitersWithoutPilingUp()
        {
            var release = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            var executions = 0;
            int Factory()
            {
                Interlocked.Increment(ref executions);
                return release.Task.Result;
            }
            var flight = new SingleFlight<int>();

            var first = flight.GetOrStart(Factory);

            await Assert.ThrowsAsync<TimeoutException>(() => first.WaitAsync(TimeSpan.FromMilliseconds(50)));
            var second = flight.GetOrStart(Factory);
            Assert.Same(first, second);
            Assert.Equal(1, executions);

            release.SetResult(7);
            Assert.Equal(7, await second);
        }

        [Fact]
        public async Task CompletedExecutionIsReplaced()
        {
            var executions = 0;
            var flight = new SingleFlight<int>();

            var first = flight.GetOrStart(() => Interlocked.Increment(ref executions));
            Assert.Equal(1, await first);

            var second = flight.GetOrStart(() => Interlocked.Increment(ref executions));
            Assert.NotSame(first, second);
            Assert.Equal(2, await second);
        }

        [Fact]
        public async Task FailedExecutionSurfacesTheOriginalExceptionAndIsReplaced()
        {
            var executions = 0;
            var flight = new SingleFlight<int>();
            int Factory()
            {
                Interlocked.Increment(ref executions);
                throw new InvalidOperationException("boom");
            }

            await Assert.ThrowsAsync<InvalidOperationException>(() => flight.GetOrStart(Factory));
            await Assert.ThrowsAsync<InvalidOperationException>(() => flight.GetOrStart(Factory));

            Assert.Equal(2, executions);
        }

        [Fact]
        public async Task ResultIsSharedBetweenCallers()
        {
            using var gate = new ManualResetEventSlim();
            var flight = new SingleFlight<List<string>>();

            // 第一次执行被 gate 挡住仍在途，第二个调用者必须拿到同一个任务，而不是自己再执行一次。
            var a = flight.GetOrStart(() =>
            {
                gate.Wait();
                return new List<string> { "device" };
            });
            var b = flight.GetOrStart(() => new List<string> { "other" });
            gate.Set();

            Assert.Same(a, b);
            Assert.Equal("device", (await a)[0]);
        }
    }
}
