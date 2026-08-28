using System;
using System.Threading;
using System.Threading.Tasks;

using Modbus;

using TouchSocket.Core;
using TouchSocket.Sockets;

namespace Example.RawMessageViewer
{
    /// <summary>
    /// 报文查看示例。
    /// 演示三种获取收发报文的方式，可按需任选其一，也可并存：
    /// 1. 请求/响应对象属性（RequestMemory / ResponseMemory）—— 事后审计，任意时刻可读；
    /// 2. 主站事件（RawMessageReceived）—— 请求完成后一次性观测本次请求与响应报文，交付独立副本可安全保留；
    /// 3. TouchSocket 插件（ITcpSendingPlugin / ITcpReceivedPlugin）—— 网络层字节级拦截，与协议无关。
    /// </summary>
    public class Driver
    {
        private const int ServerPort = 51010;
        private const byte SlaveId = 1;

        private static async Task<int> Main(string[] args)
        {
            var cts = new CancellationTokenSource();
            Console.CancelKeyPress += (s, e) => cts.Cancel();

            try { await RunAsync(cts.Token).ConfigureAwait(false); }
            catch (Exception e) { Console.WriteLine($"运行出错: {e.Message}"); }

            Console.WriteLine("按任意键退出...");
            if (!Console.IsInputRedirected) { Console.ReadKey(); }
            return 0;
        }

        private static async Task RunAsync(CancellationToken ct)
        {
            Console.WriteLine("=== 报文查看示例（属性 / 事件 / 插件 三种方式对比） ===");

            // --- 从站初始化（本机回环，模拟 Modbus TCP 设备，无需串口硬件） ---
            var dataLocater = new ModbusDataLocater(20, 20, 20, 20);
            dataLocater.HoldingRegisters.Write(0, new short[] { 11, 22, 33, 44 });
            dataLocater.Coils.Write(0, new bool[] { true, false, true, true });
            dataLocater.DiscreteInputs.Write(0, new bool[] { false, true, false, true, true });

            var slave = new ModbusTcpSlave();
            await slave.SetupAsync(config =>
            {
                config.SetListenIPHosts(new IPHost[] { new IPHost($"127.0.0.1:{ServerPort}") });
                config.ConfigurePlugins(a =>
                {
                    a.AddModbusSlavePoint(options =>
                    {
                        options.SlaveId = SlaveId;
                        options.IgnoreSlaveId = false;
                        options.DataLocater = dataLocater;
                    });
                });
            }).ConfigureAwait(false);
            await slave.StartAsync(CancellationToken.None).ConfigureAwait(false);
            Console.WriteLine($"[从站] 监听 127.0.0.1:{ServerPort}, SlaveId={SlaveId}");

            // --- 主站初始化：事件与插件同时挂载，演示并存互不干扰 ---
            using var master = new ModbusTcpMaster();

            // 方式2：主站事件。收到响应后触发（无论响应成功与否，异常响应也会触发），同时携带本次请求与响应报文（均为独立副本，回调内可直接保留）
            master.RawMessageReceived += (s, e) =>
            {
                if (!e.RequestMemory.IsEmpty)
                {
                    Console.WriteLine($"[事件 RawMessageReceived] TX: {e.RequestMemory.Span.ToHexString(" ")}");
                }
                Console.WriteLine($"[事件 RawMessageReceived] RX: {e.ResponseMemory.Span.ToHexString(" ")}");
            };

            await master.SetupAsync(config =>
            {
                config.SetRemoteIPHost(new IPHost($"127.0.0.1:{ServerPort}"));
                // 方式3：TouchSocket 插件（网络层原始字节，协议无关）。发送/接收时实时回调，可即时获取报文，但请求与响应分属两个回调，需自行配对（如按TransactionId）
                config.ConfigurePlugins(a =>
                {
                    a.Add<TcpRawTracePlugin>();
                    a.AddTcpSendingPlugin((client, e) =>
                    {
                        Console.WriteLine($"[插件 AddTcpSendingPlugin  ] TX: {e.Memory.Span.ToHexString(" ")}");
                        return e.InvokeNext();
                    });
                    a.AddTcpReceivedPlugin((client, e) =>
                    {
                        if (e.RequestInfo is IModbusResponse response)
                        {
                            Console.WriteLine($"[插件 AddTcpReceivedPlugin ] RX: {response.ResponseMemory.Span.ToHexString(" ")}");
                        }
                        return e.InvokeNext();
                    });
                });
            }).ConfigureAwait(false);
            await master.ConnectAsync(CancellationToken.None).ConfigureAwait(false);
            Console.WriteLine("[主站] 已连接（事件与插件已同时挂载）");

            try
            {
                Console.WriteLine("\n--- FC03 读保持寄存器: 起始地址=0, 数量=4 ---");
                var response = await master.ReadHoldingRegistersAsync(SlaveId, 0, 4).ConfigureAwait(false);

                // 方式1：请求/响应对象属性（在 await 返回后任意时刻读取）
                Console.WriteLine();
                Console.WriteLine($"[属性 RequestMemory ] TX: {response.Request.RequestMemory.Span.ToHexString(" ")}");
                Console.WriteLine($"[属性 ResponseMemory] RX: {response.ResponseMemory.Span.ToHexString(" ")}");

                var shorts = response.Data.ToShorts();
                Console.WriteLine($"[属性] 解析寄存器值: {string.Join(", ", shorts)}");

                Console.WriteLine("\n--- FC06 写单寄存器: 地址=0, 值=1234 ---");
                var writeResponse = await master.WriteSingleRegisterAsync(SlaveId, 0, (short)1234).ConfigureAwait(false);
                Console.WriteLine($"[属性 RequestMemory ] TX: {writeResponse.Request.RequestMemory.Span.ToHexString(" ")}");
                Console.WriteLine($"[属性 ResponseMemory] RX: {writeResponse.ResponseMemory.Span.ToHexString(" ")}");

                // --- FC01/FC02：使用 ReadCoilsResponseAsync / ReadDiscreteInputsResponseAsync 获取完整响应对象 ---
                Console.WriteLine("\n--- FC01 读线圈（ReadCoilsResponseAsync）: 起始地址=0, 数量=4 ---");
                var coilsResponse = await master.ReadCoilsResponseAsync(SlaveId, 0, 4).ConfigureAwait(false);
                Console.WriteLine($"[属性 RequestMemory ] TX: {coilsResponse.Request.RequestMemory.Span.ToHexString(" ")}");
                Console.WriteLine($"[属性 ResponseMemory] RX: {coilsResponse.ResponseMemory.Span.ToHexString(" ")}");
                var coils = TouchSocketBitConverter.Default.ToValues<bool>(coilsResponse.Data.Span).Slice(0, 4);
                Console.WriteLine($"[属性] 解析线圈值: {string.Join(", ", coils.ToArray())}");

                Console.WriteLine("\n--- FC02 读离散输入（ReadDiscreteInputsResponseAsync）: 起始地址=0, 数量=5 ---");
                var inputsResponse = await master.ReadDiscreteInputsResponseAsync(SlaveId, 0, 5).ConfigureAwait(false);
                Console.WriteLine($"[属性 RequestMemory ] TX: {inputsResponse.Request.RequestMemory.Span.ToHexString(" ")}");
                Console.WriteLine($"[属性 ResponseMemory] RX: {inputsResponse.ResponseMemory.Span.ToHexString(" ")}");
                var inputs = TouchSocketBitConverter.Default.ToValues<bool>(inputsResponse.Data.Span).Slice(0, 5);
                Console.WriteLine($"[属性] 解析离散输入值: {string.Join(", ", inputs.ToArray())}");

                // --- 写线圈：FC05 单线圈 / FC15 多线圈 ---
                Console.WriteLine("\n--- FC05 写单线圈: 地址=1, 值=true ---");
                var writeCoilResponse = await master.WriteSingleCoilAsync(SlaveId, 1, true).ConfigureAwait(false);
                Console.WriteLine($"[属性 RequestMemory ] TX: {writeCoilResponse.Request.RequestMemory.Span.ToHexString(" ")}");
                Console.WriteLine($"[属性 ResponseMemory] RX: {writeCoilResponse.ResponseMemory.Span.ToHexString(" ")}");

                Console.WriteLine("\n--- FC15 写多线圈: 地址=4, 值=true,false,true ---");
                var writeCoilsResponse = await master.WriteMultipleCoilsAsync(SlaveId, 4, new bool[] { true, false, true }).ConfigureAwait(false);
                Console.WriteLine($"[属性 RequestMemory ] TX: {writeCoilsResponse.Request.RequestMemory.Span.ToHexString(" ")}");
                Console.WriteLine($"[属性 ResponseMemory] RX: {writeCoilsResponse.ResponseMemory.Span.ToHexString(" ")}");

                // --- 异常响应场景：读取未定义的寄存器区域，从站返回异常码。
                // 事件仍会触发（无论响应成功与否），携带双方完整报文，可作与下位机对账的定责证据 ---
                Console.WriteLine("\n--- FC03 读越界地址（从站将返回异常响应）: 起始地址=100, 数量=4 ---");
                try
                {
                    await master.ReadHoldingRegistersAsync(SlaveId, 100, 4).ConfigureAwait(false);
                }
                catch (ModbusResponseException ex)
                {
                    Console.WriteLine($"[属性] 捕获异常: {ex.Message} (ErrorCode={ex.ErrorCode})，上方[事件]输出即本次事务的TX/RX证据");
                }
            }
            finally
            {
                await slave.StopAsync(CancellationToken.None).ConfigureAwait(false);
                slave.Dispose();
            }

            Console.WriteLine("\n=== 示例结束 ===");
        }
    }

    /// <summary>
    /// 方式3：TouchSocket 插件级报文拦截。
    /// 工作在网络适配器层：OnTcpSending 拿到即将写入网络的字节，OnTcpReceived 拿到解析后的请求信息。
    /// 与主站事件可并存，互不干扰。
    /// </summary>
    public sealed class TcpRawTracePlugin : PluginBase, ITcpSendingPlugin, ITcpReceivedPlugin
    {
        public Task OnTcpSending(ITcpSession client, SendingEventArgs e)
        {
            Console.WriteLine($"[插件 OnTcpSending  ] TX: {e.Memory.Span.ToHexString(" ")}");
            return e.InvokeNext();
        }

        public Task OnTcpReceived(ITcpSession client, ReceivedDataEventArgs e)
        {
            if (e.RequestInfo is IModbusResponse response)
            {
                Console.WriteLine($"[插件 OnTcpReceived ] RX: {response.ResponseMemory.Span.ToHexString(" ")}");
            }
            return e.InvokeNext();
        }
    }
}
