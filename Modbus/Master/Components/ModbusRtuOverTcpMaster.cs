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
/// 基于Tcp协议，且使用Rtu数据格式的Modbus主站接口
/// </summary>
public class ModbusRtuOverTcpMaster : TcpClientBase, IModbusRtuOverTcpMaster
{
    /// <summary>
    /// 基于Tcp协议，且使用Rtu数据格式的Modbus主站接口
    /// </summary>
    public ModbusRtuOverTcpMaster()
    {
        this.Protocol = TouchSocketModbusUtility.ModbusRtuOverTcp;
    }

    /// <summary>
    /// 获取或设置功能码处理器注册表，默认使用<see cref="ModbusFunctionHandlerRegistry.Default"/>
    /// </summary>
    public ModbusFunctionHandlerRegistry FunctionHandlerRegistry { get; } = ModbusFunctionHandlerRegistry.Default;

    /// <summary>
    /// 获取或设置是否严格校验响应的从站号与功能码必须与请求一致，默认<see langword="true"/>。
    /// <para>
    /// Rtu帧没有事务号，若不校验则上一台从站的迟到帧会完成下一次请求，关闭后即恢复该旧行为。
    /// </para>
    /// </summary>
    public bool StrictResponseMatching { get; set; } = true;

    /// <summary>
    /// 当接收到响应后触发（无论响应成功与否），请求与响应报文配对后延迟至请求完成时一次性交付（与RequestMemory/ResponseMemory属性同视角）。事件参数携带本次请求与响应的完整帧字节（含CRC校验），为独立副本。请求超时或取消时不触发
    /// <para>若需实时拦截请求/响应报文（发送与接收时即刻回调，需自行配对），请使用TouchSocket插件（如AddTcpSendingPlugin/AddTcpReceivedPlugin）</para>
    /// </summary>
    public event EventHandler<RawMessageEventArgs> RawMessageReceived;

    private void RaiseRawMessageReceived(ReadOnlyMemory<byte> requestMemory, ReadOnlyMemory<byte> responseMemory)
    {
        this.RawMessageReceived?.Invoke(this, new RawMessageEventArgs(requestMemory, responseMemory));
    }

    /// <inheritdoc/>
    public async Task<IModbusResponse> SendModbusRequestAsync(IModbusRequest request, CancellationToken cancellationToken)
    {
        await this.m_semaphoreSlimForRequest.WaitAsync(cancellationToken).ConfigureDefaultAwait();

        try
        {
            // 必须在发送前创建等待源：否则响应可能在字段赋值之前到达，导致丢响应或空引用
            this.m_waitDataAsync = new TaskCompletionSource<ModbusRtuResponse>(TaskCreationOptions.RunContinuationsAsynchronously);

            var modbusRequest = new ModbusRtuRequest(request, this.FunctionHandlerRegistry);

            var userRequest = request as ModbusRequest;
            var byteBlock = new ValueByteBlock(modbusRequest.MaxLength);
            try
            {
                modbusRequest.Build(ref byteBlock);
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

            var response = await this.m_waitDataAsync.Task.WithCancellation(cancellationToken).ConfigureDefaultAwait();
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
            this.m_semaphoreSlimForRequest.Release();
        }
    }

    /// <inheritdoc/>
    protected override Task OnTcpConnecting(ConnectingEventArgs e)
    {
        this.SetAdapter(new ModbusRtuAdapter(this.FunctionHandlerRegistry));
        return base.OnTcpConnecting(e);
    }

    #region 字段

    private readonly SemaphoreSlim m_semaphoreSlimForRequest = new SemaphoreSlim(1, 1);
    private TaskCompletionSource<ModbusRtuResponse> m_waitDataAsync;

    #endregion 字段

    /// <inheritdoc/>
    protected override Task OnTcpReceived(ReceivedDataEventArgs e)
    {
        if (e.RequestInfo is ModbusRtuResponse response)
        {
            this.m_waitDataAsync?.TrySetResult(response);
        }

        return base.OnTcpReceived(e);
    }

    /// <inheritdoc/>
    public Task ConnectAsync(CancellationToken cancellationToken)
    {
        return this.TcpConnectAsync(cancellationToken);
    }
}