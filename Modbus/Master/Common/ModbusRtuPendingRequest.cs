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
/// Rtu类主站的单在途请求上下文。
/// <para>
/// Rtu帧没有事务号，响应只能与"当前在途的那一次请求"配对。把等待源绑定到请求上下文上，
/// 而不是放在可复用的公共字段里，可以保证：没有在途请求时到达的帧一定被丢弃，
/// 不会解引用空请求，也不会误完成下一次请求。
/// </para>
/// </summary>
internal sealed class ModbusRtuPendingRequest
{
    public ModbusRtuPendingRequest(IModbusRequest request)
    {
        this.Request = request;
        this.Completion = new TaskCompletionSource<ModbusRtuResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>
    /// 发起本次请求的请求对象。
    /// </summary>
    public IModbusRequest Request { get; }

    /// <summary>
    /// 与本次请求绑定的等待源。
    /// </summary>
    public TaskCompletionSource<ModbusRtuResponse> Completion { get; }
}
