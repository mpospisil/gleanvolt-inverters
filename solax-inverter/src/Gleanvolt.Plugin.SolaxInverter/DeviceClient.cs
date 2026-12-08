using Gleanvolt.Modbus;

namespace Gleanvolt.Plugin.SolaxInverter;

/// <summary>
/// The plugin's <see cref="ModbusDevice"/> as the one client the driver was written for: every exchange goes to the
/// address in use at the time, so a saved address takes effect at the next read without a new driver, and the
/// driver's own state (what it armed, the export marker) carries over.
/// </summary>
internal sealed class DeviceClient(ModbusDevice device) : IModbusClient
{
    // The device's client connects as it is used.
    public bool IsConnected => true;

    public Task ConnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task<ushort[]> ReadHoldingRegistersAsync(ushort startAddress, ushort numberOfPoints, CancellationToken cancellationToken = default) =>
        device.UseAsync(client => client.ReadHoldingRegistersAsync(startAddress, numberOfPoints, cancellationToken), cancellationToken);

    public Task<ushort[]> ReadInputRegistersAsync(ushort startAddress, ushort numberOfPoints, CancellationToken cancellationToken = default) =>
        device.UseAsync(client => client.ReadInputRegistersAsync(startAddress, numberOfPoints, cancellationToken), cancellationToken);

    public Task WriteSingleRegisterAsync(ushort address, ushort value, CancellationToken cancellationToken = default) =>
        device.UseAsync(async client =>
        {
            await client.WriteSingleRegisterAsync(address, value, cancellationToken).ConfigureAwait(false);
            return true;
        }, cancellationToken);

    public Task WriteMultipleRegistersAsync(ushort startAddress, ushort[] values, CancellationToken cancellationToken = default) =>
        device.UseAsync(async client =>
        {
            await client.WriteMultipleRegistersAsync(startAddress, values, cancellationToken).ConfigureAwait(false);
            return true;
        }, cancellationToken);

    // The host owns the device.
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
