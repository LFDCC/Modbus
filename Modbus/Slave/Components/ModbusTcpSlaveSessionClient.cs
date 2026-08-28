namespace Modbus
{
    public abstract class ModbusTcpSlaveSessionClient : TcpSessionClientBase
    {
        protected override Task OnTcpConnecting(ConnectingEventArgs e)
        {
            ModbusTcpSlaveSessionClient slaveSessionClient = this;
            slaveSessionClient.SetAdapter((SingleStreamDataHandlingAdapter)new ModbusTcpAdapterForSlave());
            return base.OnTcpConnecting(e);
        }

        internal Task InternalSendAsync(
          ModbusTcpResponseForSlave modbusTcpResponseForSlave)
        {
            return this.ProtectedSendAsync<ModbusTcpResponseForSlave>(modbusTcpResponseForSlave, CancellationToken.None);
        }
    }
}
