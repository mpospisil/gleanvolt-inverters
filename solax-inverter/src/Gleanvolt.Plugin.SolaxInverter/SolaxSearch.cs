using System.Net;
using Gleanvolt.Modbus;

namespace Gleanvolt.Plugin.SolaxInverter;

/// <summary>
/// How the plugin finds its inverter: every host that accepts a connection on Modbus port 502 and answers as a SolaX
/// inverter (a state of charge, and a serial number with a model prefix), named by the model its serial number gives.
/// The host in use is asked through the plugin's own connection. Reads only.
/// </summary>
public sealed class SolaxSearch(ModbusDevice device)
{
    public const int Port = 502;

    public Task<IReadOnlyList<FoundDevice>> FindAsync(IReadOnlyList<IPAddress> hosts, CancellationToken cancellationToken) =>
        device.FindAsync(hosts, Port, DescribeAsync, cancellationToken);

    /// <summary>What answers at <paramref name="address"/>, as the search would list it; null when it isn't a SolaX inverter.</summary>
    public Task<string?> ProbeAsync(DeviceAddress address, CancellationToken cancellationToken) =>
        device.AtAsync(address, 1, client => DescribeAsync(client, cancellationToken), cancellationToken);

    /// <summary>The serial number at holding 0x0000, or null when the device keeps none there.</summary>
    internal static async Task<string?> SerialAsync(IModbusClient client, CancellationToken cancellationToken) =>
        SolaxModels.DecodeSerialNumber(await client.ReadHoldingRegistersAsync(
            InverterRegisterMap.SerialNumberStart, InverterRegisterMap.SerialNumberCount, cancellationToken).ConfigureAwait(false));

    private static async Task<string?> DescribeAsync(IModbusClient client, CancellationToken cancellationToken)
    {
        try
        {
            if (!(await new SolaxInverterDriver(client, new InMemoryDriverStateStore()).ProbeAsync(cancellationToken).ConfigureAwait(false)).Recognised)
            {
                return null;
            }

            var serial = await SerialAsync(client, cancellationToken).ConfigureAwait(false);
            return SolaxInverter.ModelOf(serial) is { } model ? $"{model} ({serial})" : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }
}
