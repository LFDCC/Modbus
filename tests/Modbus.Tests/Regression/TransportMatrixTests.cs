using System;
using System.Threading;
using System.Threading.Tasks;

using Modbus;
using Xunit;

namespace Modbus.Tests.Regression
{
    /// <summary>
    /// 全流程回归：四种在进程内可测的传输，跑完 9 个标准功能码 + 两类错误路径。
    /// 串口传输需要真实/虚拟串口对，不在自动回归范围内。
    /// </summary>
    public class TransportMatrixTests
    {
        [Theory]
        [InlineData(TransportKind.Tcp)]
        [InlineData(TransportKind.Udp)]
        [InlineData(TransportKind.RtuOverTcp)]
        [InlineData(TransportKind.RtuOverUdp)]
        public async Task AllFunctionCodes_RoundTrip(TransportKind kind)
        {
            await using var fx = await TransportMatrix.StartAsync(kind);
            var master = fx.Master;
            const byte slave = TransportMatrix.SlaveId;

            // FC01 读线圈
            var coils = await master.ReadCoilsAsync(slave, 0, 16);
            for (var i = 0; i < 16; i++)
            {
                Assert.Equal(TransportMatrix.Coil(i), coils.Span[i]);
            }

            // FC02 读离散输入
            var discrete = await master.ReadDiscreteInputsAsync(slave, 0, 16);
            for (var i = 0; i < 16; i++)
            {
                Assert.Equal(TransportMatrix.Discrete(i), discrete.Span[i]);
            }

            // FC03 读保持寄存器
            var holding = (await master.ReadHoldingRegistersAsync(slave, 0, 16)).Data.ToShorts();
            for (var i = 0; i < 16; i++)
            {
                Assert.Equal(TransportMatrix.Holding(i), holding[i]);
            }

            // FC04 读输入寄存器
            var input = (await master.ReadInputRegistersAsync(slave, 0, 16)).Data.ToShorts();
            for (var i = 0; i < 16; i++)
            {
                Assert.Equal(TransportMatrix.Input(i), input[i]);
            }

            // FC05 写单线圈
            await master.WriteSingleCoilAsync(slave, 1024, true);
            Assert.True((await master.ReadCoilsAsync(slave, 1024, 1)).Span[0]);
            await master.WriteSingleCoilAsync(slave, 1024, false);
            Assert.False((await master.ReadCoilsAsync(slave, 1024, 1)).Span[0]);

            // FC06 写单寄存器
            await master.WriteSingleRegisterAsync(slave, 1024, (short)1234);
            Assert.Equal((short)1234, (await master.ReadHoldingRegistersAsync(slave, 1024, 1)).Data.ToShorts()[0]);

            // FC15 写多线圈
            var coilValues = new bool[] { true, false, true, true, false, true, false, false };
            await master.WriteMultipleCoilsAsync(slave, 1100, coilValues);
            var readCoils = await master.ReadCoilsAsync(slave, 1100, (ushort)coilValues.Length);
            for (var i = 0; i < coilValues.Length; i++)
            {
                Assert.Equal(coilValues[i], readCoils.Span[i]);
            }

            // FC16 写多寄存器
            await master.WriteMultipleRegistersAsync(slave, 1100, ToBytes((short)11, (short)22, (short)33));
            Assert.Equal(new short[] { 11, 22, 33 }, (await master.ReadHoldingRegistersAsync(slave, 1100, 3)).Data.ToShorts());

            // FC23 读写多寄存器：读回写前值，写入新值
            var readWrite = (await master.ReadWriteMultipleRegistersAsync(
                slave, 0, 2, 1200, ToBytes((short)77, (short)88))).Data.ToShorts();
            Assert.Equal(new short[] { TransportMatrix.Holding(0), TransportMatrix.Holding(1) }, readWrite);
            Assert.Equal(new short[] { 77, 88 }, (await master.ReadHoldingRegistersAsync(slave, 1200, 2)).Data.ToShorts());
        }

        [Theory]
        [InlineData(TransportKind.Tcp)]
        [InlineData(TransportKind.Udp)]
        [InlineData(TransportKind.RtuOverTcp)]
        [InlineData(TransportKind.RtuOverUdp)]
        public async Task IllegalAddress_ThrowsAddressInvalid(TransportKind kind)
        {
            await using var fx = await TransportMatrix.StartAsync(kind);

            var ex = await Assert.ThrowsAsync<ModbusResponseException>(
                () => fx.Master.ReadHoldingRegistersAsync(
                    TransportMatrix.SlaveId,
                    (ushort)(TransportMatrix.Partition - 2),
                    10));

            Assert.Equal(ModbusErrorCode.AddressInvalid, ex.ErrorCode);
        }

        [Theory]
        [InlineData(TransportKind.Tcp)]
        [InlineData(TransportKind.Udp)]
        [InlineData(TransportKind.RtuOverTcp)]
        [InlineData(TransportKind.RtuOverUdp)]
        public async Task UnknownSlave_TimesOut(TransportKind kind)
        {
            await using var fx = await TransportMatrix.StartAsync(kind);

            await Assert.ThrowsAsync<TimeoutException>(
                () => fx.Master.ReadHoldingRegistersAsync(2, 0, 1, 300, CancellationToken.None));
        }

        private static byte[] ToBytes(params short[] values)
        {
            var bytes = new byte[values.Length * 2];
            for (var i = 0; i < values.Length; i++)
            {
                bytes[i * 2] = (byte)(values[i] >> 8);
                bytes[i * 2 + 1] = (byte)values[i];
            }
            return bytes;
        }
    }
}
