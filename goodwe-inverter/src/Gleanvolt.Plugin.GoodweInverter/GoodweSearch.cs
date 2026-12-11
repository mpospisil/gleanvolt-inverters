using System.Net;
using Gleanvolt.Modbus;

namespace Gleanvolt.Plugin.GoodweInverter;

/// <summary>
/// How the plugin finds its inverter: every host that accepts a connection on Modbus port 502 and reports a GoodWe model
/// name on unit 247. The host in use is asked through the plugin's own connection: the dongle takes few clients. Reads
/// only.
/// </summary>
public sealed class GoodweSearch(ModbusDevice device)
{
    public const int Port = 502;

    public Task<IReadOnlyList<FoundDevice>> FindAsync(IReadOnlyList<IPAddress> hosts, CancellationToken cancellationToken) =>
        device.FindAsync(hosts, Port, GoodweRegisterMap.DefaultUnitId, DescribeAsync, cancellationToken);

    /// <summary>What answers at <paramref name="address"/>, as the search would list it; null when it isn't a GoodWe.</summary>
    public Task<string?> ProbeAsync(DeviceAddress address, CancellationToken cancellationToken) =>
        device.AtAsync(address, GoodweRegisterMap.DefaultUnitId, client => DescribeAsync(client, cancellationToken), cancellationToken);

    private static async Task<string?> DescribeAsync(IModbusClient client, CancellationToken cancellationToken)
    {
        try
        {
            var name = await new GoodweEtDriver(client).ReadModelNameAsync(cancellationToken).ConfigureAwait(false);
            return GoodweEtDriver.IsGoodwe(name) ? name : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }
}
