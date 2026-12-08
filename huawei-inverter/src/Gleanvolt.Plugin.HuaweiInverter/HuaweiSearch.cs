using System.Net;
using Gleanvolt.Modbus;

namespace Gleanvolt.Plugin.HuaweiInverter;

/// <summary>
/// How the plugin finds its inverter: every host that accepts a connection on Modbus port 502 and reports a SUN2000
/// model name, through the SDongle on unit 1. The host in use is asked through the plugin's own connection: the
/// dongle and the EMMA take few clients. Reads only.
/// </summary>
public sealed class HuaweiSearch(ModbusDevice device)
{
    public const int Port = 502;

    public Task<IReadOnlyList<FoundDevice>> FindAsync(IReadOnlyList<IPAddress> hosts, CancellationToken cancellationToken) =>
        device.FindAsync(hosts, Port, DescribeAsync, cancellationToken);

    /// <summary>What answers at <paramref name="address"/>, as the search would list it; null when it isn't a SUN2000.</summary>
    public Task<string?> ProbeAsync(DeviceAddress address, CancellationToken cancellationToken) =>
        device.AtAsync(address, 1, client => DescribeAsync(client, cancellationToken), cancellationToken);

    private static async Task<string?> DescribeAsync(IModbusClient client, CancellationToken cancellationToken)
    {
        try
        {
            var name = await new HuaweiSun2000Driver(client).ReadModelNameAsync(cancellationToken).ConfigureAwait(false);
            return HuaweiSun2000Driver.IsSun2000(name) ? name : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }
}
