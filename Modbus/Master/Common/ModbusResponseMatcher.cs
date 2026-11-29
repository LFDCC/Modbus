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
/// 请求与响应的配对校验。
/// <para>
/// 事务号（TID）只保证"报文属于同一次会话"，不保证"报文属于同一个从站"。
/// 一条Tcp连接挂多台从站、或网关改写了单元标识符时，仅按TID配对会把别的从站数据静默交给调用方。
/// </para>
/// </summary>
internal static class ModbusResponseMatcher
{
    /// <summary>
    /// 判断响应的从站号与功能码是否与请求一致（不抛异常）。
    /// </summary>
    /// <param name="request">发起本次请求的请求对象。</param>
    /// <param name="response">收到的响应对象。</param>
    /// <returns>一致时返回<see langword="true"/>，否则返回<see langword="false"/>。</returns>
    public static bool IsMatched(IModbusRequest request, IModbusResponse response)
    {
        return response.SlaveId == request.SlaveId
            && response.FunctionCode == request.FunctionCode;
    }

    /// <summary>
    /// 校验响应的从站号与功能码是否与请求一致。
    /// </summary>
    /// <param name="request">发起本次请求的请求对象。</param>
    /// <param name="response">按事务号配对到的响应对象。</param>
    /// <exception cref="ModbusResponseException">
    /// 从站号不一致时错误码为<see cref="ModbusErrorCode.SlaveIdMismatch"/>；
    /// 功能码不一致时错误码为<see cref="ModbusErrorCode.FunctionCodeMismatch"/>。
    /// </exception>
    public static void EnsureMatched(IModbusRequest request, IModbusResponse response)
    {
        if (response.SlaveId != request.SlaveId)
        {
            throw new ModbusResponseException(ModbusErrorCode.SlaveIdMismatch);
        }

        if (response.FunctionCode != request.FunctionCode)
        {
            throw new ModbusResponseException(ModbusErrorCode.FunctionCodeMismatch);
        }
    }
}
