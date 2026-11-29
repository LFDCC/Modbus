using System.Threading;
using System.Threading.Tasks;

using Modbus;
using TouchSocket.Core;
using TouchSocket.Sockets;
using Xunit;

namespace Modbus.Tests.Regression
{
    /// <summary>
    /// 并发回归：TCP 主站多线程读写不得串数据；RTU 主站在并发调用下必须保持单在途。
    /// </summary>
    public class ConcurrencyRegressionTests
    {
        [Fact]
        public async Task TcpMaster_ConcurrentReadWrite_NoCrossTalk()
        {
            await using var fx = await TransportMatrix.StartAsync(TransportKind.Tcp);

            const int callers = 8;
            const int iterations = 30;
            var tasks = new Task[callers];
            for (var c = 0; c < callers; c++)
            {
                var caller = c;
                tasks[caller] = Task.Run(async () =>
                {
                    var address = (ushort)(2048 + caller);
                    for (var i = 0; i < iterations; i++)
                    {
                        var value = (short)(caller * 100 + i);
                        await fx.Master.WriteSingleRegisterAsync(TransportMatrix.SlaveId, address, value);
                        var read = (await fx.Master.ReadHoldingRegistersAsync(TransportMatrix.SlaveId, address, 1)).Data.ToShorts()[0];
                        Assert.Equal(value, read);
                    }
                });
            }

            await Task.WhenAll(tasks);
        }

        [Fact]
        public async Task RtuOverTcp_ConcurrentCallers_AreSerialized()
        {
            await using var slave = new RawRtuTcpSlave();
            using var master = new ModbusRtuOverTcpMaster();
            await master.SetupAsync(c => c.SetRemoteIPHost(new IPHost($"127.0.0.1:{slave.Port}")));
            await master.ConnectAsync(CancellationToken.None);

            var connection = await slave.AcceptAsync();

            const int callers = 4;
            const int iterations = 10;

            // 假从站每条请求延迟 5ms 再回包，并统计观测到的最大在途请求数
            var echo = RawRtuTcpSlave.EchoAsync(connection, callers * iterations, 5);

            var tasks = new Task[callers];
            for (var c = 0; c < callers; c++)
            {
                var caller = c;
                tasks[caller] = Task.Run(async () =>
                {
                    for (var i = 0; i < iterations; i++)
                    {
                        var read = await master.ReadHoldingRegistersAsync(
                            TransportMatrix.SlaveId, (ushort)caller, 1, 3000, CancellationToken.None);
                        Assert.Equal((short)caller, read.Data.ToShorts()[0]);
                    }
                });
            }

            await Task.WhenAll(tasks);
            Assert.Equal(1, await echo);
        }
    }
}
