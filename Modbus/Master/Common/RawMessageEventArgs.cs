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
/// 原始报文事件参数。携带一次请求-响应交互的完整帧字节（TCP含MBAP头，RTU含CRC校验）。
/// 请求与响应已配对，在请求完成时一并交付；为独立副本，事件回调结束后可安全保留
/// </summary>
public sealed class RawMessageEventArgs : EventArgs
{
    /// <summary>
    /// 请求报文字节。为独立副本，事件回调结束后可安全保留
    /// </summary>
    public ReadOnlyMemory<byte> RequestMemory { get; }

    /// <summary>
    /// 响应报文字节。为独立副本，事件回调结束后可安全保留
    /// </summary>
    public ReadOnlyMemory<byte> ResponseMemory { get; }

    internal RawMessageEventArgs(ReadOnlyMemory<byte> requestMemory, ReadOnlyMemory<byte> responseMemory)
    {
        this.RequestMemory = requestMemory;
        this.ResponseMemory = responseMemory;
    }

    /// <inheritdoc/>
    public override string ToString()
    {
        if (this.RequestMemory.IsEmpty)
        {
            return $"RX: {this.ResponseMemory.Span.ToHexString(" ")}";
        }

        return $"TX: {this.RequestMemory.Span.ToHexString(" ")}\r\nRX: {this.ResponseMemory.Span.ToHexString(" ")}";
    }
}
