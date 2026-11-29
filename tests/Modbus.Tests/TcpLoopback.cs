using System;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

using Modbus;
using TouchSocket.Core;
using TouchSocket.Sockets;
using Xunit;

namespace Modbus.Tests
{
    /// <summary>
    /// 一个 TCP 主从回环测试夹具：在分配的端口上启动一个 ModbusTcpSlave，
    /// 并提供一个可连接的主站工厂。作为 xUnit 类夹具，随测试类创建一次、销毁一次。
    /// </summary>
    public sealed class TcpLoopback : IAsyncLifetime, IAsyncDisposable
    {
        public const int Partition = 4096;
        public const int Region = 256;

        private ModbusTcpSlave m_slave;
        private readonly System.Collections.Generic.List<ModbusTcpMaster> m_masters = new System.Collections.Generic.List<ModbusTcpMaster>();

        public int Port { get; private set; }
        public byte SlaveId { get; } = 1;
        public ModbusDataLocater Data { get; private set; }

        public static short Holding(int i) => (short)((i * 7 + 3) & 0x7FFF);
        public static short Input(int i) => (short)((i * 11 + 5) & 0x7FFF);
        public static bool Coil(int i) => (i % 3) == 0;
        public static bool Discrete(int i) => (i % 2) == 0;

        public static int FreePort()
        {
            // 用高位静态计数器分配端口，避开系统动态端口范围与已知保留段；
            // 配合 StartAsync 中的绑定重试，彻底避免“探测-释放-复用”造成的端口竞争。
            return Interlocked.Increment(ref s_nextPort);
        }

        private static int s_nextPort = 19000;

        public async Task StartAsync()
        {
            var data = new ModbusDataLocater(Partition, Partition, Partition, Partition);
            var h = new short[Region];
            var inp = new short[Region];
            var co = new bool[Region];
            var di = new bool[Region];
            for (var i = 0; i < Region; i++)
            {
                h[i] = Holding(i);
                inp[i] = Input(i);
                co[i] = Coil(i);
                di[i] = Discrete(i);
            }

            data.HoldingRegisters.Write(0, h);
            data.InputRegisters.Write(0, inp);
            data.Coils.Write(0, co);
            data.DiscreteInputs.Write(0, di);
            this.Data = data;

            // 端口分配与监听绑定必须原子：FreePort() 的"探测后释放再用"在并行测试下会撞车。
            // 这里直接让从站在指定端口上重试启动，直到绑定成功。
            Exception last = null;
            for (var attempt = 0; attempt < 20; attempt++)
            {
                this.Port = FreePort();
                var slave = new ModbusTcpSlave();
                try
                {
                    await slave.SetupAsync(c =>
                    {
                        c.SetListenIPHosts(new IPHost[] { new IPHost($"127.0.0.1:{this.Port}") });
                        c.ConfigurePlugins(a => a.AddModbusSlavePoint(o =>
                        {
                            o.SlaveId = this.SlaveId;
                            o.IgnoreSlaveId = false;
                            o.DataLocater = data;
                        }));
                    });
                    await slave.StartAsync(CancellationToken.None);
                    this.m_slave = slave;
                    return;
                }
                catch (Exception ex)
                {
                    last = ex;
                    try { slave.Dispose(); } catch { }
                }
            }

            throw new InvalidOperationException("无法为测试夹具绑定端口", last);
        }

        public async Task<ModbusTcpMaster> NewMasterAsync()
        {
            var master = new ModbusTcpMaster();
            await master.SetupAsync(c => c.SetRemoteIPHost(new IPHost($"127.0.0.1:{this.Port}")));
            await master.ConnectAsync(CancellationToken.None);
            this.m_masters.Add(master);
            return master;
        }

        /// <summary>连接一个新的主站（不纳入夹具统一释放，由调用方负责）。</summary>
        public async Task<ModbusTcpMaster> ConnectUntrackedAsync()
        {
            var master = new ModbusTcpMaster();
            await master.SetupAsync(c => c.SetRemoteIPHost(new IPHost($"127.0.0.1:{this.Port}")));
            await master.ConnectAsync(CancellationToken.None);
            return master;
        }

        public async ValueTask DisposeAsync()
        {
            foreach (var m in this.m_masters)
            {
                try { m.Dispose(); } catch { }
            }

            if (this.m_slave != null)
            {
                try { await this.m_slave.StopAsync(CancellationToken.None); } catch { }
                try { this.m_slave.Dispose(); } catch { }
            }
        }

        // IAsyncLifetime：作为 xUnit 类夹具时由框架调用
        async Task IAsyncLifetime.InitializeAsync() => await this.StartAsync();
        async Task IAsyncLifetime.DisposeAsync() => await this.DisposeAsync();
    }
}
