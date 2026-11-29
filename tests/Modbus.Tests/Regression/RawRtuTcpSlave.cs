using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

using Modbus;

using NetTcpClient = System.Net.Sockets.TcpClient;

namespace Modbus.Tests.Regression
{
    /// <summary>
    /// 原始报文级 Modbus RTU over TCP 假从站：只做收发，不模拟寄存器。
    /// 支持多连接，用于验证主站超时后的重连与迟到帧隔离。
    /// </summary>
    internal sealed class RawRtuTcpSlave : IAsyncDisposable
    {
        private readonly TcpListener m_listener;
        private readonly List<NetTcpClient> m_clients = new List<NetTcpClient>();

        public RawRtuTcpSlave()
        {
            this.Port = TcpLoopback.FreePort();
            this.m_listener = new TcpListener(IPAddress.Loopback, this.Port);
            this.m_listener.Start();
        }

        public int Port { get; }

        public async Task<NetTcpClient> AcceptAsync()
        {
            var client = await this.m_listener.AcceptTcpClientAsync().ConfigureAwait(false);
            this.m_clients.Add(client);
            return client;
        }

        /// <summary>读取一帧 FC03 请求（固定 8 字节）。</summary>
        public static async Task<byte[]> ReadRequestAsync(NetTcpClient client)
        {
            var stream = client.GetStream();
            var frame = new byte[8];
            var offset = 0;
            while (offset < frame.Length)
            {
                var read = await stream.ReadAsync(frame.AsMemory(offset), CancellationToken.None).ConfigureAwait(false);
                if (read == 0)
                {
                    throw new IOException("master closed the connection");
                }
                offset += read;
            }
            return frame;
        }

        public static async Task SendAsync(NetTcpClient client, byte[] frame)
        {
            var stream = client.GetStream();
            await stream.WriteAsync(frame, CancellationToken.None).ConfigureAwait(false);
        }

        public static async Task TrySendAsync(NetTcpClient client, byte[] frame)
        {
            try
            {
                await SendAsync(client, frame).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // 连接已被主站关闭，迟到帧本就应被丢弃
            }
        }

        /// <summary>
        /// 按 FC03 请求逐条回包，返回观测到的最大在途请求数。
        /// 主站固定串行（在途请求恒为 1），因此该值应为 1。
        /// </summary>
        public static async Task<int> EchoAsync(NetTcpClient client, int requestCount, int delayMilliseconds)
        {
            var maxInFlight = 0;
            var inFlight = 0;
            for (var i = 0; i < requestCount; i++)
            {
                var request = await ReadRequestAsync(client).ConfigureAwait(false);
                var current = Interlocked.Increment(ref inFlight);
                if (current > maxInFlight)
                {
                    maxInFlight = current;
                }

                if (delayMilliseconds > 0)
                {
                    await Task.Delay(delayMilliseconds).ConfigureAwait(false);
                }

                var address = (ushort)((request[2] << 8) | request[3]);
                var quantity = (ushort)((request[4] << 8) | request[5]);
                var data = new byte[quantity * 2];
                for (var j = 0; j < quantity; j++)
                {
                    var value = (short)(address + j);
                    data[j * 2] = (byte)(value >> 8);
                    data[j * 2 + 1] = (byte)value;
                }

                await SendAsync(client, Response(request[0], (FunctionCode)request[1], data)).ConfigureAwait(false);
                Interlocked.Decrement(ref inFlight);
            }
            return maxInFlight;
        }

        /// <summary>构造 FC03 响应：[slave][0x03][byteCount][data...][crcLo][crcHi]。</summary>
        public static byte[] Response(byte slaveId, FunctionCode functionCode, byte[] data)
        {
            var frame = new byte[data.Length + 5];
            frame[0] = slaveId;
            frame[1] = (byte)functionCode;
            frame[2] = (byte)data.Length;
            data.CopyTo(frame, 3);
            var crc = Crc(frame.AsSpan(0, 3 + data.Length));
            frame[^2] = (byte)(crc & 0xFF);
            frame[^1] = (byte)(crc >> 8);
            return frame;
        }

        private static ushort Crc(ReadOnlySpan<byte> data)
        {
            ushort crc = 0xFFFF;
            foreach (var b in data)
            {
                crc ^= b;
                for (var i = 0; i < 8; i++)
                {
                    crc = (crc & 1) != 0 ? (ushort)((crc >> 1) ^ 0xA001) : (ushort)(crc >> 1);
                }
            }
            return crc;
        }

        public ValueTask DisposeAsync()
        {
            foreach (var client in this.m_clients)
            {
                try { client.Dispose(); } catch { }
            }
            try { this.m_listener.Stop(); } catch { }
            return default;
        }
    }
}
