//------------------------------------------------------------------------------
//  此代码版权（除特别声明或在XREF结尾的命名空间的代码）归作者本人若汝棋茗所有
//  源代码使用协议遵循本仓库的开源协议及附加协议，若本仓库没有设置，则按MIT开源协议授权
//  CSDN博客：https://blog.csdn.net/qq_40374647
//  哔哩哔哩视频：https://space.bilibili.com/94253567
//  Gitee源代码仓库：https://gitee.com/RRQM_Home
//  Github源代码仓库：https://github.com/RRQM
//  API首页：https://touchsocket.net/
//  交流QQ群：234762506
//  感谢您的下载和使用
//------------------------------------------------------------------------------


namespace Modbus;

/// <summary>
/// 基于Tcp协议的Modbus客户端
/// </summary>
public class ModbusTcpMaster : TcpClientBase, IModbusTcpMaster
{
    private readonly SemaphoreSlim m_semaphoreSlim;
    private readonly WaitHandlePool<ModbusTcpResponse> m_waitHandlePool;

    /// <summary>
    /// 基于Tcp协议的Modbus客户端（最多允许10个并发在途请求）
    /// </summary>
    public ModbusTcpMaster() : this(10)
    {
    }

    /// <summary>
    /// 基于Tcp协议的Modbus客户端
    /// </summary>
    /// <param name="maxConcurrency">
    /// 最大并发在途请求数。Modbus是严格的请求-响应协议，多数从站与串口服务器网关只能承载1个在途请求，
    /// 因此并发数建议设为1，由调用方自行串行化。
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxConcurrency"/>小于1。</exception>
    public ModbusTcpMaster(int maxConcurrency)
    {
        if (maxConcurrency < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxConcurrency));
        }

        this.m_semaphoreSlim = new SemaphoreSlim(maxConcurrency, maxConcurrency);
        this.Protocol = TouchSocketModbusUtility.ModbusTcp;
        this.m_waitHandlePool = new WaitHandlePool<ModbusTcpResponse>(0, ushort.MaxValue);
    }

    /// <summary>
    /// 获取或设置是否严格校验响应的从站号与功能码必须与请求一致，默认<see langword="true"/>。
    /// <para>
    /// 关闭后恢复旧行为（只按事务号配对，不校验从站号/功能码），仅建议在网关会改写从站号等特殊场景下使用。
    /// </para>
    /// </summary>
    public bool StrictResponseMatching { get; set; } = true;

    /// <summary>
    /// 获取或设置功能码处理器注册表，默认使用<see cref="ModbusFunctionHandlerRegistry.Default"/>
    /// </summary>
    public ModbusFunctionHandlerRegistry FunctionHandlerRegistry { get; } = ModbusFunctionHandlerRegistry.Default;

    /// <summary>
    /// 当接收到响应后触发（无论响应成功与否），请求与响应报文配对后延迟至请求完成时一次性交付（与RequestMemory/ResponseMemory属性同视角）。事件参数携带本次请求与响应的完整帧字节（含MBAP头），为独立副本。请求超时或取消时不触发
    /// <para>若需实时拦截请求/响应报文（发送与接收时即刻回调，需自行配对），请使用TouchSocket插件（如AddTcpSendingPlugin/AddTcpReceivedPlugin）</para>
    /// </summary>
    public event EventHandler<RawMessageEventArgs> RawMessageReceived;

    private void RaiseRawMessageReceived(ReadOnlyMemory<byte> requestMemory, ReadOnlyMemory<byte> responseMemory)
    {
        this.RawMessageReceived?.Invoke(this, new RawMessageEventArgs(requestMemory, responseMemory));
    }

    /// <inheritdoc/>
    public Task ConnectAsync(CancellationToken cancellationToken)
    {
        return this.TcpConnectAsync(cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<IModbusResponse> SendModbusRequestAsync(IModbusRequest request, CancellationToken cancellationToken)
    {
        await this.m_semaphoreSlim.WaitAsync(cancellationToken).ConfigureDefaultAwait();
        try
        {
            var waitData = this.m_waitHandlePool.GetWaitDataAsync(out var sign);
            try
            {
                var modbusTcpRequest = new ModbusTcpRequest((ushort)sign, request, this.FunctionHandlerRegistry);

                var userRequest = request as ModbusRequest;
                var byteBlock = new ValueByteBlock(modbusTcpRequest.MaxLength);
                try
                {
                    modbusTcpRequest.Build(ref byteBlock);
                    if (userRequest != null)
                    {
                        userRequest.RequestMemory = byteBlock.Memory.ToArray();
                    }
                    await this.ProtectedSendAsync(byteBlock.Memory, cancellationToken).ConfigureDefaultAwait();
                }
                finally
                {
                    byteBlock.Dispose();
                }

                var waitDataStatus = await waitData.WaitAsync(cancellationToken).ConfigureDefaultAwait();
                waitDataStatus.ThrowIfNotRunning();

                var response = waitData.CompletedData;
                response.Request = request;
                this.RaiseRawMessageReceived(request.RequestMemory, response.ResponseMemory);
                TouchSocketModbusThrowHelper.ThrowIfNotSuccess(response.ErrorCode);
                if (this.StrictResponseMatching)
                {
                    ModbusResponseMatcher.EnsureMatched(request, response);
                }
                return response;
            }
            finally
            {
                waitData.Dispose();
            }
        }
        finally
        {
            this.m_semaphoreSlim.Release();
        }
    }

    /// <inheritdoc/>
    protected override Task OnTcpConnecting(ConnectingEventArgs e)
    {
        this.SetAdapter(new ModbusTcpAdapterForPoll(this.FunctionHandlerRegistry));
        return base.OnTcpConnecting(e);
    }

    /// <inheritdoc/>
    protected override Task OnTcpReceived(ReceivedDataEventArgs e)
    {
        if (e.RequestInfo is ModbusTcpResponse response)
        {
            this.m_waitHandlePool.Set(response);
        }
        return base.OnTcpReceived(e);
    }
}