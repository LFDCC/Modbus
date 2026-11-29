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
/// 基于串口的Modbus主站接口
/// </summary>
public class ModbusRtuMaster : SerialPortClientBase, IModbusRtuMaster
{
    /// <summary>
    /// 基于串口的Modbus主站接口
    /// </summary>
    public ModbusRtuMaster()
    {
        this.Protocol = TouchSocketModbusUtility.ModbusRtu;
    }

    /// <summary>
    /// 获取或设置功能码处理器注册表，默认使用<see cref="ModbusFunctionHandlerRegistry.Default"/>
    /// </summary>
    public ModbusFunctionHandlerRegistry FunctionHandlerRegistry { get; } = ModbusFunctionHandlerRegistry.Default;

    /// <summary>
    /// 当接收到响应后触发（无论响应成功与否），请求与响应报文配对后延迟至请求完成时一次性交付（与RequestMemory/ResponseMemory属性同视角）。事件参数携带本次请求与响应的完整帧字节（含CRC校验），为独立副本。请求超时或取消时不触发
    /// <para>若需实时拦截请求/响应报文（发送与接收时即刻回调，需自行配对），请使用TouchSocket插件（如AddSerialSendingPlugin/AddSerialReceivedPlugin）</para>
    /// </summary>
    public event EventHandler<RawMessageEventArgs> RawMessageReceived;

    private void RaiseRawMessageReceived(ReadOnlyMemory<byte> requestMemory, ReadOnlyMemory<byte> responseMemory)
    {
        this.RawMessageReceived?.Invoke(this, new RawMessageEventArgs(requestMemory, responseMemory));
    }

    /// <inheritdoc/>
    public Task ConnectAsync(CancellationToken cancellationToken)
    {
        return base.SerialPortConnectAsync(cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<IModbusResponse> SendModbusRequestAsync(IModbusRequest request, CancellationToken cancellationToken)
    {
        await this.m_semaphoreSlimForRequest.WaitAsync(cancellationToken).ConfigureDefaultAwait();

        try
        {
            await this.ResynchronizeIfDesynchronizedAsync(cancellationToken).ConfigureDefaultAwait();

            // 等待源必须与本次请求绑定，并且在发送前挂上：
            // 否则响应可能在字段赋值之前到达，被丢给一个尚不存在的等待者。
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
                // 先摘除在途请求，再释放信号量：之后到达的帧一律丢弃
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
    /// 关闭连接（丢弃收发缓冲）是唯一可靠的做法。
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
    protected override Task OnSerialConnecting(ConnectingEventArgs e)
    {
        this.SetAdapter(new ModbusRtuAdapter(this.FunctionHandlerRegistry));
        return base.OnSerialConnecting(e);
    }

    #region 字段

    private readonly SemaphoreSlim m_semaphoreSlimForRequest = new SemaphoreSlim(1, 1);
    private ModbusRtuPendingRequest m_pending;
    private int m_desynchronized;

    #endregion 字段

    /// <inheritdoc/>
    protected override Task OnSerialReceived(ReceivedDataEventArgs e)
    {
        if (e.RequestInfo is ModbusRtuResponse response)
        {
            // 接收线程与请求线程并发：先取快照，m_pending 可能已被 finally 置空
            var pending = Volatile.Read(ref this.m_pending);
            if (pending != null && this.SetRun(pending.Request, response))
            {
                pending.Completion.TrySetResult(response);
            }
        }
        return base.OnSerialReceived(e);
    }

    /// <summary>
    /// 验证Modbus请求和响应是否匹配
    /// </summary>
    /// <param name="modbusRequest">Modbus请求</param>
    /// <param name="response">Modbus响应</param>
    /// <returns>如果请求和响应匹配则返回<see langword="true"/>，否则返回<see langword="false"/></returns>
    protected virtual bool SetRun(IModbusRequest modbusRequest, IModbusResponse response)
    {
        if (modbusRequest == null || response == null)
        {
            return false;
        }

        if (modbusRequest.SlaveId != response.SlaveId)
        {
            return false;
        }

        if (modbusRequest.FunctionCode != response.FunctionCode)
        {
            return false;
        }
        return true;
    }
}
