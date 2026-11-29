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
    /// 开启时，不匹配的响应帧会被直接丢弃，本次请求继续等待自己的响应（直到超时）。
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
            await this.ResynchronizeIfDesynchronizedAsync(cancellationToken).ConfigureDefaultAwait();

            // 必须在发送前创建等待源：否则响应可能在字段赋值之前到达，导致丢响应或空引用
            var pending = new ModbusRtuPendingRequest(request);
            Volatile.Write(ref this.m_pending, pending);

            try
            {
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

                var response = await pending.Completion.Task.WithCancellation(cancellationToken).ConfigureDefaultAwait();
                response.Request = request;
                this.RaiseRawMessageReceived(request.RequestMemory, response.ResponseMemory);
                TouchSocketModbusThrowHelper.ThrowIfNotSuccess(response.ErrorCode);
                if (this.StrictResponseMatching)
                {
                    // 接收处已按同一规则过滤，这里保留作为最后一道防线
                    ModbusResponseMatcher.EnsureMatched(request, response);
                }
                return response;
            }
            catch (OperationCanceledException)
            {
                // 超时/取消：从站仍可能回一帧，链路自此刻起不可信
                Interlocked.Exchange(ref this.m_desynchronized, 1);
                throw;
            }
            finally
            {
                Volatile.Write(ref this.m_pending, null);
            }
        }
        finally
        {
            this.m_semaphoreSlimForRequest.Release();
        }
    }

    /// <summary>
    /// 超时/取消后重建链路，确保迟到的响应帧不会进入下一次请求。
    /// <para>
    /// Rtu帧没有事务号，无法从报文上区分"上一轮的迟到帧"和"本轮的响应"，
    /// 关闭连接（丢弃接收缓冲）是唯一可靠的做法。
    /// </para>
    /// </summary>
    private async Task ResynchronizeIfDesynchronizedAsync(CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref this.m_desynchronized) == 0)
        {
            return;
        }

        Interlocked.Exchange(ref this.m_desynchronized, 0);

        await this.CloseAsync("modbus rtu link desynchronized", CancellationToken.None).ConfigureDefaultAwait();

        try
        {
            await this.ConnectAsync(cancellationToken).ConfigureDefaultAwait();
        }
        catch
        {
            // 重连失败要把脏标记还回去，下一次请求继续尝试清理
            Interlocked.Exchange(ref this.m_desynchronized, 1);
            throw;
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
    private ModbusRtuPendingRequest m_pending;
    private int m_desynchronized;

    #endregion 字段

    /// <inheritdoc/>
    protected override Task OnTcpReceived(ReceivedDataEventArgs e)
    {
        if (e.RequestInfo is ModbusRtuResponse response)
        {
            // 接收线程与请求线程并发：先取快照，m_pending 可能已被 finally 置空
            var pending = Volatile.Read(ref this.m_pending);
            if (pending != null && this.IsMatched(pending.Request, response))
            {
                pending.Completion.TrySetResult(response);
            }
        }

        return base.OnTcpReceived(e);
    }

    /// <summary>
    /// 判断响应是否属于当前在途请求。关闭<see cref="StrictResponseMatching"/>后任意帧都会完成请求（旧行为）。
    /// </summary>
    private bool IsMatched(IModbusRequest request, IModbusResponse response)
    {
        return !this.StrictResponseMatching || ModbusResponseMatcher.IsMatched(request, response);
    }

    /// <inheritdoc/>
    public Task ConnectAsync(CancellationToken cancellationToken)
    {
        return this.TcpConnectAsync(cancellationToken);
    }
}
