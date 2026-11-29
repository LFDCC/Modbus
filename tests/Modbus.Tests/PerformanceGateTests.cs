using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

using Modbus;
using Xunit;

namespace Modbus.Tests
{
    /// <summary>
    /// 性能回归门禁：在回环上做一段短压测，断言吞吐与错误率不低于阈值。
    /// 阈值刻意设得宽松（CI 环境抖动大），只用于拦截"数量级级的性能退化"，
    /// 而非精确基准。可用环境变量 MODBUS_PERF_GATE=off 关闭。
    /// </summary>
    public class PerformanceGateTests : IClassFixture<TcpLoopback>
    {
        private readonly TcpLoopback m_fx;

        public PerformanceGateTests(TcpLoopback fx)
        {
            this.m_fx = fx;
        }

        private static bool GateEnabled =>
            !string.Equals(Environment.GetEnvironmentVariable("MODBUS_PERF_GATE"), "off", StringComparison.OrdinalIgnoreCase);

        [Fact]
        public async Task SustainedRead_MeetsThroughputFloor()
        {
            if (!GateEnabled)
            {
                return;
            }

            const int clients = 8;
            const int durationMs = 2000;
            const double minRps = 2000; // 宽松下限：本机实测约数万 req/s，CI 上留足余量

            var masters = new ModbusTcpMaster[clients];
            for (var i = 0; i < clients; i++)
            {
                masters[i] = await this.m_fx.NewMasterAsync();
            }

            long total = 0;
            long failed = 0;
            var sw = Stopwatch.StartNew();
            using var cts = new CancellationTokenSource(durationMs);
            var tasks = new Task[clients];
            for (var i = 0; i < clients; i++)
            {
                var m = masters[i];
                tasks[i] = Task.Run(async () =>
                {
                    var rng = new Random(i * 7919 + 1);
                    while (!cts.IsCancellationRequested)
                    {
                        try
                        {
                            var start = (ushort)rng.Next(0, TcpLoopback.Region - 32);
                            var qty = (ushort)rng.Next(4, 32);
                            var r = await m.ReadHoldingRegistersAsync(this.m_fx.SlaveId, start, qty, 5000, cts.Token);
                            var s = r.Data.ToShorts();
                            var ok = s.Length >= qty;
                            for (var k = 0; ok && k < qty; k++)
                            {
                                if (s[k] != TcpLoopback.Holding(start + k)) ok = false;
                            }

                            Interlocked.Increment(ref total);
                            if (!ok) Interlocked.Increment(ref failed);
                        }
                        catch (OperationCanceledException) { break; }
                        catch { Interlocked.Increment(ref failed); }
                    }
                }, CancellationToken.None);
            }

            try { await Task.WhenAll(tasks); } catch { }
            sw.Stop();

            var rps = total / Math.Max(0.001, sw.Elapsed.TotalSeconds);
            var errRate = total == 0 ? 1.0 : (double)failed / total;

            Assert.True(total > 0, "没有产生任何请求");
            Assert.True(errRate < 0.001, $"错误率过高：{errRate:P3}（total={total}, failed={failed}）");
            Assert.True(rps >= minRps, $"吞吐低于门限：{rps:N0} req/s < {minRps:N0} req/s");
        }
    }
}
