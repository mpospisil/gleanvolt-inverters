
using Gleanvolt.Modbus;

namespace Gleanvolt.Plugin.GoodweInverter;

/// <summary>
/// Many Modbus devices serve one client at a time, so the plugin keeps to its own connection: an exchange with the
/// address in use goes through it; any other address gets a client of its own.
/// </summary>
internal static class OwnConnection
{
    public static async Task<T> AtAsync<T>(
        this ModbusDevice device,
        DeviceAddress address,
        byte unitId,
        Func<IModbusClient, Task<T>> exchange,
        CancellationToken cancellationToken)
    {
        if (address == device.Address && unitId == device.UnitId)
        {
            return await device.UseAsync(exchange, cancellationToken).ConfigureAwait(false);
        }

        await using var client = device.ClientFor(address, unitId);
        return await exchange(client).ConfigureAwait(false);
    }

    /// <summary>
    /// Searches <paramref name="hosts"/> with <paramref name="probe"/> on <paramref name="unitId"/>: the host in use through the plugin's own
    /// connection, left out of the port scan, which would open a second one; the others as LanScan does.
    /// </summary>
    public static async Task<IReadOnlyList<FoundDevice>> FindAsync(
        this ModbusDevice device,
        IReadOnlyList<System.Net.IPAddress> hosts,
        int port,
        byte unitId,
        Func<IModbusClient, CancellationToken, Task<string?>> probe,
        CancellationToken cancellationToken)
    {
        var inUse = device.Address;
        var isInUse = (System.Net.IPAddress host) => inUse is not null && host.ToString() == inUse.Host;

        var found = (await LanScan.SearchAsync(
            [.. hosts.Where(host => !isInUse(host))],
            port,
            (address, token) => device.AtAsync(address, unitId, client => probe(client, token), token),
            cancellationToken).ConfigureAwait(false)).ToList();

        if (inUse is not null && hosts.Any(isInUse))
        {
            try
            {
                if (await device.AtAsync(inUse, device.UnitId, client => probe(client, cancellationToken), cancellationToken).ConfigureAwait(false) is { } description)
                {
                    found.Add(new FoundDevice(inUse, description));
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Not answering now: the search finds nothing there, as for any other host.
            }
        }

        return [.. found.OrderBy(inverter => inverter.Address.Host, StringComparer.Ordinal)];
    }
}
