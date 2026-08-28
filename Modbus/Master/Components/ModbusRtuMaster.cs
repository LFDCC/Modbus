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
    private IModbusRequest m_modbusRequest;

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
            this.m_modbusRequest = request;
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

            this.m_waitDataAsync = new TaskCompletionSource<ModbusRtuResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
            var response = await this.m_waitDataAsync.Task.WithCancellation(cancellationToken).ConfigureDefaultAwait();

            response.Request = request;
            this.RaiseRawMessageReceived(request.RequestMemory, response.ResponseMemory);
            TouchSocketModbusThrowHelper.ThrowIfNotSuccess(response.ErrorCode);
            return response;
        }
        finally
        {
            this.m_modbusRequest = default;
            this.m_semaphoreSlimForRequest.Release();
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
    private TaskCompletionSource<ModbusRtuResponse> m_waitDataAsync;

    #endregion 字段

    /// <inheritdoc/>
    protected override Task OnSerialReceived(ReceivedDataEventArgs e)
    {
        if (e.RequestInfo is ModbusRtuResponse response)
        {
            var result = this.SetRun(this.m_modbusRequest, response);
            if (result)
            {
                this.m_waitDataAsync?.TrySetResult(response);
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