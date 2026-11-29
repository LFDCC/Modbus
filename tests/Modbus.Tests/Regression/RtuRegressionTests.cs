using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

using Modbus;
using TouchSocket.Core;
using TouchSocket.Sockets;
using Xunit;

namespace Modbus.Tests.Regression
{
    /// <summary>
    /// RTU 配对回归：超时后的迟到帧、总线上的杂帧、无在途请求时的帧，都不得串到下一次请求。
    /// 串口端到端需要真实/虚拟串口对，这里用 RTU-over-TCP 覆盖同一套接收/配对逻辑，
    /// 串口独有的空请求保护用反射直接验证。
    /// </summary>
    public class RtuRegressionTests
    {
        [Fact]
        public async Task LateFrameAfterTimeout_DoesNotReachNextRequest()
        {
            await using var slave = new RawRtuTcpSlave();
            using var master = new ModbusRtuOverTcpMaster();
            await master.SetupAsync(c => c.SetRemoteIPHost(new IPHost($"127.0.0.1:{slave.Port}")));
            await master.ConnectAsync(CancellationToken.None);

            var first = await slave.AcceptAsync();

            // 请求 1：不回包，触发超时
            var timedOut = master.ReadHoldingRegistersAsync(1, 0, 1, 300, CancellationToken.None);
            await RawRtuTcpSlave.ReadRequestAsync(first);
            await Assert.ThrowsAsync<TimeoutException>(() => timedOut);

            // 请求 2：超时后应先重连，旧连接上的迟到帧不能进来
            var next = master.ReadHoldingRegistersAsync(1, 1, 1, 3000, CancellationToken.None);
            var second = await slave.AcceptAsync().WaitAsync(TimeSpan.FromSeconds(5));
            await RawRtuTcpSlave.ReadRequestAsync(second);

            await RawRtuTcpSlave.TrySendAsync(first, RawRtuTcpSlave.Response(1, FunctionCode.ReadHoldingRegisters, new byte[] { 0x11, 0x11 }));
            await RawRtuTcpSlave.SendAsync(second, RawRtuTcpSlave.Response(1, FunctionCode.ReadHoldingRegisters, new byte[] { 0x22, 0x22 }));

            var value = (ushort)(await next).Data.ToShorts()[0];

            Assert.NotSame(first, second);
            Assert.Equal((ushort)0x2222, value);
        }

        [Fact]
        public async Task StrayFrameFromAnotherSlave_IsDropped_CorrectResponseCompletes()
        {
            await using var slave = new RawRtuTcpSlave();
            using var master = new ModbusRtuOverTcpMaster();
            await master.SetupAsync(c => c.SetRemoteIPHost(new IPHost($"127.0.0.1:{slave.Port}")));
            await master.ConnectAsync(CancellationToken.None);

            var connection = await slave.AcceptAsync();
            var read = master.ReadHoldingRegistersAsync(1, 0, 1, 3000, CancellationToken.None);
            await RawRtuTcpSlave.ReadRequestAsync(connection);

            // 先来一帧别的从站（站号 2，功能码相同），再来本站的正确响应
            await RawRtuTcpSlave.SendAsync(connection, RawRtuTcpSlave.Response(2, FunctionCode.ReadHoldingRegisters, new byte[] { 0x33, 0x33 }));
            await Task.Delay(100);
            await RawRtuTcpSlave.SendAsync(connection, RawRtuTcpSlave.Response(1, FunctionCode.ReadHoldingRegisters, new byte[] { 0x44, 0x44 }));

            Assert.Equal((ushort)0x4444, (ushort)(await read).Data.ToShorts()[0]);
        }

        [Fact]
        public async Task UnsolicitedFrameWhileIdle_IsIgnored()
        {
            await using var slave = new RawRtuTcpSlave();
            using var master = new ModbusRtuOverTcpMaster();
            await master.SetupAsync(c => c.SetRemoteIPHost(new IPHost($"127.0.0.1:{slave.Port}")));
            await master.ConnectAsync(CancellationToken.None);

            var connection = await slave.AcceptAsync();

            // 空闲期到达的帧没有在途请求可配对，应被丢弃
            await Task.Delay(50);
            await RawRtuTcpSlave.SendAsync(connection, RawRtuTcpSlave.Response(1, FunctionCode.ReadHoldingRegisters, new byte[] { 0x55, 0x55 }));
            await Task.Delay(100);

            var read = master.ReadHoldingRegistersAsync(1, 0, 1, 3000, CancellationToken.None);
            await RawRtuTcpSlave.ReadRequestAsync(connection);
            await RawRtuTcpSlave.SendAsync(connection, RawRtuTcpSlave.Response(1, FunctionCode.ReadHoldingRegisters, new byte[] { 0x66, 0x66 }));

            Assert.Equal((ushort)0x6666, (ushort)(await read).Data.ToShorts()[0]);
        }

        [Fact]
        public void SerialSetRun_WithNullRequest_ReturnsFalse()
        {
            using var master = new ModbusRtuMaster();

            var responseType = typeof(ModbusRtuMaster).Assembly.GetType("Modbus.ModbusRtuResponse", throwOnError: true);
            var response = (ModbusRequest)Activator.CreateInstance(responseType, nonPublic: true);
            response.SlaveId = 1;
            response.FunctionCode = FunctionCode.ReadHoldingRegisters;

            var setRun = typeof(ModbusRtuMaster).GetMethod("SetRun", BindingFlags.Instance | BindingFlags.NonPublic);

            // 超时/取消后接收路径拿到的就是 null；这里不得抛空引用
            Assert.False((bool)setRun.Invoke(master, new object[] { null, response }));
        }
    }
}
