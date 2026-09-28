using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using SideDesk.Services.Voice;
using Xunit;

namespace SideDesk.Tests
{
    /// <summary>解码调度器（ADR-0014）：定稿保序不丢 / 中间结果只留最新 / 取消 / 排空 / 单任务失败不拖垮链</summary>
    public class VoiceDecodeSchedulerTests
    {
        private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

        [Fact]
        public async Task 定稿_保序且一个不丢()
        {
            using var sch = new VoiceDecodeScheduler();
            var order = new List<int>();
            for (int i = 0; i < 6; i++)
            {
                int n = i;
                sch.EnqueueFinal(_ => { lock (order) order.Add(n); return Task.CompletedTask; });
            }
            Assert.True(await sch.DrainAsync(Patience));
            Assert.Equal(new[] { 0, 1, 2, 3, 4, 5 }, order);
        }

        [Fact]
        public async Task 中间结果_只保留最新一个()
        {
            using var sch = new VoiceDecodeScheduler();
            var gate = new TaskCompletionSource();
            var ran = new List<int>();

            sch.EnqueueFinal(_ => gate.Task);        // 占住唯一串行链，让后面的中间结果排不进去
            for (int i = 0; i < 5; i++)
            {
                int n = i;
                sch.EnqueuePartial(_ => { lock (ran) ran.Add(n); return Task.CompletedTask; });
            }
            gate.SetResult();

            Assert.True(await sch.DrainAsync(Patience));
            Assert.Single(ran);                       // 中间结果的价值随时间衰减：只跑最新那个
            Assert.Equal(4, ran[0]);
        }

        [Fact]
        public async Task 取消中间结果_未启动的丢弃_在途的不再计入()
        {
            using var sch = new VoiceDecodeScheduler();
            var gate = new TaskCompletionSource();
            bool partialRan = false;
            var finalRan = false;

            sch.EnqueueFinal(_ => gate.Task);
            sch.EnqueuePartial(_ => { partialRan = true; return Task.CompletedTask; });
            sch.CancelPartials();
            sch.EnqueueFinal(_ => { finalRan = true; return Task.CompletedTask; });   // 定稿不能被连累
            gate.SetResult();

            Assert.True(await sch.DrainAsync(Patience));
            Assert.False(partialRan);
            Assert.True(finalRan);
        }

        [Fact]
        public async Task 单个任务抛异常_不拖垮后续()
        {
            using var sch = new VoiceDecodeScheduler();
            bool after = false;
            sch.EnqueueFinal(_ => throw new InvalidOperationException("boom"));
            sch.EnqueueFinal(_ => { after = true; return Task.CompletedTask; });
            Assert.True(await sch.DrainAsync(Patience));
            Assert.True(after);
        }

        [Fact]
        public async Task 空队列_Drain立即返回真()
        {
            using var sch = new VoiceDecodeScheduler();
            Assert.True(await sch.DrainAsync(Patience));
        }

        [Fact]
        public async Task Dispose后入队_被忽略且不崩()
        {
            var sch = new VoiceDecodeScheduler();
            sch.Dispose();
            bool ran = false;
            sch.EnqueueFinal(_ => { ran = true; return Task.CompletedTask; });
            sch.EnqueuePartial(_ => { ran = true; return Task.CompletedTask; });
            sch.CancelPartials();
            await Task.Delay(30);
            Assert.False(ran);
        }
    }
}
