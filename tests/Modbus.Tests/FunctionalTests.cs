using System;
using System.Threading;
using System.Threading.Tasks;

using Modbus;
using Xunit;

namespace Modbus.Tests
{
    /// <summary>
    /// 功能正确性测试：覆盖全部 9 个标准功能码的读写往返 + 负向/边界用例。
    /// 这些测试是 CI 回归门禁的基础（保证功能不被破坏）。
    /// 用类夹具共享一个从站，减少端口与套接字churn。
    /// </summary>
    public class FunctionalTests : IClassFixture<TcpLoopback>
    {
        private readonly TcpLoopback m_fx;
        private readonly ModbusTcpMaster m_master;

        public FunctionalTests(TcpLoopback fx)
        {
            this.m_fx = fx;
            this.m_master = fx.NewMasterAsync().GetAwaiter().GetResult();
        }

        [Fact]
        public async Task FC01_ReadCoils_ReturnsPattern()
        {
            var v = await this.m_master.ReadCoilsAsync(this.m_fx.SlaveId, 0, 16);
            for (var i = 0; i < 16; i++)
            {
                Assert.Equal(TcpLoopback.Coil(i), v.Span[i]);
            }
        }

        [Fact]
        public async Task FC02_ReadDiscreteInputs_ReturnsPattern()
        {
            var v = await this.m_master.ReadDiscreteInputsAsync(this.m_fx.SlaveId, 0, 16);
            for (var i = 0; i < 16; i++)
            {
                Assert.Equal(TcpLoopback.Discrete(i), v.Span[i]);
            }
        }

        [Fact]
        public async Task FC03_ReadHoldingRegisters_ReturnsPattern()
        {
            var r = await this.m_master.ReadHoldingRegistersAsync(this.m_fx.SlaveId, 0, 16);
            var s = r.Data.ToShorts();
            for (var i = 0; i < 16; i++)
            {
                Assert.Equal(TcpLoopback.Holding(i), s[i]);
            }
        }

        [Fact]
        public async Task FC04_ReadInputRegisters_ReturnsPattern()
        {
            var r = await this.m_master.ReadInputRegistersAsync(this.m_fx.SlaveId, 0, 16);
            var s = r.Data.ToShorts();
            for (var i = 0; i < 16; i++)
            {
                Assert.Equal(TcpLoopback.Input(i), s[i]);
            }
        }

        [Fact]
        public async Task FC05_WriteSingleCoil_RoundTrips()
        {
            await this.m_master.WriteSingleCoilAsync(this.m_fx.SlaveId, 1024, true);
            var back = await this.m_master.ReadCoilsAsync(this.m_fx.SlaveId, 1024, 1);
            Assert.True(back.Span[0]);

            await this.m_master.WriteSingleCoilAsync(this.m_fx.SlaveId, 1024, false);
            back = await this.m_master.ReadCoilsAsync(this.m_fx.SlaveId, 1024, 1);
            Assert.False(back.Span[0]);
        }

        [Fact]
        public async Task FC06_WriteSingleRegister_RoundTrips()
        {
            await this.m_master.WriteSingleRegisterAsync(this.m_fx.SlaveId, 1024, (short)-12345);
            var back = await this.m_master.ReadHoldingRegistersAsync(this.m_fx.SlaveId, 1024, 1);
            Assert.Equal((short)-12345, back.Data.ToShorts()[0]);
        }

        [Fact]
        public async Task FC15_WriteMultipleCoils_RoundTrips()
        {
            var vals = new bool[] { true, false, true, true, false, false, true, false, true, true };
            await this.m_master.WriteMultipleCoilsAsync(this.m_fx.SlaveId, 1088, vals);
            var back = await this.m_master.ReadCoilsAsync(this.m_fx.SlaveId, 1088, (ushort)vals.Length);
            for (var i = 0; i < vals.Length; i++)
            {
                Assert.Equal(vals[i], back.Span[i]);
            }
        }

        [Fact]
        public async Task FC16_WriteMultipleRegisters_RoundTrips()
        {
            var vals = new short[] { 100, -200, 300, -400, 32767, -32768 };
            await this.m_master.WriteMultipleRegistersAsync(this.m_fx.SlaveId, 1088, vals.ToMemoryBytes());
            var back = await this.m_master.ReadHoldingRegistersAsync(this.m_fx.SlaveId, 1088, (ushort)vals.Length);
            var s = back.Data.ToShorts();
            for (var i = 0; i < vals.Length; i++)
            {
                Assert.Equal(vals[i], s[i]);
            }
        }

        [Fact]
        public async Task FC23_ReadWriteMultipleRegisters_ReadsAndWrites()
        {
            var writeValues = new short[] { 7, 8, 9, 10 };
            var r = await this.m_master.ReadWriteMultipleRegistersAsync(this.m_fx.SlaveId, 0, 8, 1152, writeValues.ToMemoryBytes());
            var read = r.Data.ToShorts();
            for (var i = 0; i < 8; i++)
            {
                Assert.Equal(TcpLoopback.Holding(i), read[i]);
            }

            var verify = await this.m_master.ReadHoldingRegistersAsync(this.m_fx.SlaveId, 1152, (ushort)writeValues.Length);
            var s = verify.Data.ToShorts();
            for (var i = 0; i < writeValues.Length; i++)
            {
                Assert.Equal(writeValues[i], s[i]);
            }
        }

        // ---------------- 负向 / 边界 ----------------

        [Fact]
        public async Task IllegalAddress_Throws_AddressInvalid()
        {
            var ex = await Assert.ThrowsAsync<ModbusResponseException>(
                () => this.m_master.ReadHoldingRegistersAsync(this.m_fx.SlaveId, 60000, 4, 2000, CancellationToken.None));
            Assert.Equal(ModbusErrorCode.AddressInvalid, ex.ErrorCode);
        }

        [Fact]
        public async Task BoundaryOverflow_Throws_AddressInvalid()
        {
            var start = (ushort)(TcpLoopback.Partition - 4);
            var ex = await Assert.ThrowsAsync<ModbusResponseException>(
                () => this.m_master.ReadHoldingRegistersAsync(this.m_fx.SlaveId, start, 16, 2000, CancellationToken.None));
            Assert.Equal(ModbusErrorCode.AddressInvalid, ex.ErrorCode);
        }

        [Fact]
        public async Task UnknownSlaveId_TimesOut()
        {
            var ghost = (byte)(this.m_fx.SlaveId == 250 ? 251 : 250);
            await Assert.ThrowsAsync<TimeoutException>(
                () => this.m_master.ReadHoldingRegistersAsync(ghost, 0, 4, 800, CancellationToken.None));
        }

        [Fact]
        public async Task UnregisteredFunctionCode_Throws_InvalidOperation()
        {
            var req = new ModbusRequest(this.m_fx.SlaveId, (FunctionCode)100);
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => this.m_master.SendModbusRequestAsync(req, 2000, CancellationToken.None));
        }
    }
}
