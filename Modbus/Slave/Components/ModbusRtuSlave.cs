namespace Modbus
{
    public class ModbusRtuSlave :
      SerialPortClientBase,
      IModbusRtuSlave,
      IDependencyClient,
      IDependencyObject,
      IDisposableObject,
      IDisposable,
      IClient,
      ILoggerObject,
      ISetupConfigObject,
      IResolverConfigObject,
      IConfigObject,
      IPluginObject,
      IResolverObject,
      IOnlineClient,
      IConnectableClient,
      IClosableClient,
      IModbusSlave
    {
        public

        Task ConnectAsync(CancellationToken cancellationToken)
        {
            return this.SerialPortConnectAsync(cancellationToken);
        }

        protected override Task OnSerialConnecting(ConnectingEventArgs e)
        {
            ModbusRtuSlave modbusRtuSlave = this;
            modbusRtuSlave.SetAdapter((SingleStreamDataHandlingAdapter)new ModbusRtuAdapterForSlave());
            return base.OnSerialConnecting(e);
        }

        internal Task InternalSendAsync(ModbusRtuResponseForSlave modbusRtuResponse)
        {
            return this.ProtectedSendAsync<ModbusRtuResponseForSlave>(modbusRtuResponse, CancellationToken.None);
        }
    }
}
