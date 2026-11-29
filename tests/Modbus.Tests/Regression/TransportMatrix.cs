using System;
using System.Threading;
using System.Threading.Tasks;

using Modbus;
using TouchSocket.Core;
using TouchSocket.Sockets;

namespace Modbus.Tests.Regression
{
    public enum TransportKind
    {
        Tcp,
        Udp,
        RtuOverTcp,
        RtuOverUdp,
    }

    /// <summary>
    /// 一次"从站 + 主站"回环。四种在进程内可测的传输用同一套数据与 API，
    /// 用于跑全功能码回归；串口需要真实/虚拟串口对，不在自动回归范围内。
    /// </summary>
    internal sealed class TransportMatrix : IAsyncDisposable
    {
        public const byte SlaveId = 1;
        public const int Partition = 4096;
        public const int Region = 256;

        private readonly object m_slave;
        private readonly IModbusMaster m_master;

        private TransportMatrix(object slave, IModbusMaster master)
        {
            this.m_slave = slave;
            this.m_master = master;
        }

        public IModbusMaster Master => this.m_master;

        public static short Holding(int i) => (short)((i * 7 + 3) & 0x7FFF);

        public static short Input(int i) => (short)((i * 11 + 5) & 0x7FFF);

        public static bool Coil(int i) => (i % 3) == 0;

        public static bool Discrete(int i) => (i % 2) == 0;

        public static async Task<TransportMatrix> StartAsync(TransportKind kind)
        {
            Exception last = null;
            for (var attempt = 0; attempt < 5; attempt++)
            {
                var port = TcpLoopback.FreePort();
                var slave = BuildSlave(kind);
                try
                {
                    await SetupSlaveAsync(slave, kind, port).ConfigureAwait(false);

                    var master = BuildMaster(kind);
                    await SetupMasterAsync(master, kind, port).ConfigureAwait(false);

                    return new TransportMatrix(slave, master);
                }
                catch (Exception ex)
                {
                    last = ex;
                    try { ((IDisposable)slave).Dispose(); } catch { }
                }
            }

            throw new InvalidOperationException($"无法为 {kind} 建立回环", last);
        }

        private static object BuildSlave(TransportKind kind) => kind switch
        {
            TransportKind.Tcp => new ModbusTcpSlave(),
            TransportKind.RtuOverTcp => new ModbusRtuOverTcpSlave(),
            TransportKind.Udp => new ModbusUdpSlave(),
            _ => new ModbusRtuOverUdpSlave(),
        };

        private static IModbusMaster BuildMaster(TransportKind kind) => kind switch
        {
            TransportKind.Tcp => new ModbusTcpMaster(),
            TransportKind.RtuOverTcp => new ModbusRtuOverTcpMaster(),
            TransportKind.Udp => new ModbusUdpMaster(),
            _ => new ModbusRtuOverUdpMaster(),
        };

        private static bool IsUdp(TransportKind kind) => kind == TransportKind.Udp || kind == TransportKind.RtuOverUdp;

        private static async Task SetupSlaveAsync(object slave, TransportKind kind, int port)
        {
            await ((ISetupConfigObject)slave).SetupAsync(c =>
            {
                if (IsUdp(kind))
                {
                    c.SetBindIPHost(new IPHost($"127.0.0.1:{port}"));
                }
                else
                {
                    c.SetListenIPHosts(new IPHost[] { new IPHost($"127.0.0.1:{port}") });
                }

                c.ConfigurePlugins(a => a.AddModbusSlavePoint(o =>
                {
                    o.SlaveId = SlaveId;
                    o.IgnoreSlaveId = false;
                    o.DataLocater = BuildData();
                }));
            }).ConfigureAwait(false);

            await ((IServiceBase)slave).StartAsync(CancellationToken.None).ConfigureAwait(false);
        }

        private static async Task SetupMasterAsync(IModbusMaster master, TransportKind kind, int port)
        {
            await master.SetupAsync(c =>
            {
                c.SetRemoteIPHost(new IPHost($"127.0.0.1:{port}"));
                if (IsUdp(kind))
                {
                    c.SetBindIPHost(new IPHost("127.0.0.1:0"));
                }
            }).ConfigureAwait(false);

            if (IsUdp(kind))
            {
                await ((IServiceBase)master).StartAsync(CancellationToken.None).ConfigureAwait(false);
            }
            else
            {
                await ((ITcpConnectableClient)master).ConnectAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }

        private static ModbusDataLocater BuildData()
        {
            var data = new ModbusDataLocater(Partition, Partition, Partition, Partition);
            var holding = new short[Region];
            var input = new short[Region];
            var coils = new bool[Region];
            var discrete = new bool[Region];
            for (var i = 0; i < Region; i++)
            {
                holding[i] = Holding(i);
                input[i] = Input(i);
                coils[i] = Coil(i);
                discrete[i] = Discrete(i);
            }

            data.HoldingRegisters.Write(0, holding);
            data.InputRegisters.Write(0, input);
            data.Coils.Write(0, coils);
            data.DiscreteInputs.Write(0, discrete);
            return data;
        }

        public async ValueTask DisposeAsync()
        {
            try { (this.m_master as IDisposable)?.Dispose(); } catch { }

            if (this.m_slave is IServiceBase service)
            {
                try { await service.StopAsync(CancellationToken.None).ConfigureAwait(false); } catch { }
            }

            try { (this.m_slave as IDisposable)?.Dispose(); } catch { }
        }
    }
}
