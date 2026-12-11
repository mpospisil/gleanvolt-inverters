using Gleanvolt.Modbus;

namespace Gleanvolt.Plugin.GoodweInverter.Tests;

/// <summary>
/// An inverter whose settings read back what was written, as the ET's lasting settings do; ReplayModbusClient and
/// FakeModbusServer keep what they were given. Every write is kept in order, as <c>ADDR=VALUE</c> (decimal), and a
/// write can be made to fail.
/// </summary>
internal sealed class LiveInverter : IModbusClient
{
    public Dictionary<ushort, ushort> Holding { get; } = [];

    public List<string> Writes { get; } = [];

    /// <summary>Called before each write; throw from it to fail the write before it lands.</summary>
    public Action<ushort>? BeforeWrite { get; set; }

    /// <summary>A failure for every read.</summary>
    public Exception? ReadFailure { get; set; }

    public static LiveInverter WithExport(bool enabled, ushort limit) => new LiveInverter().Export(enabled, limit);

    public static LiveInverter WithEms(ushort mode, ushort watts) => new LiveInverter().Ems(mode, watts);

    public LiveInverter Export(bool enabled, ushort limit)
    {
        Holding[GoodweRegisterMap.ExportLimitEnabled] = enabled ? (ushort)1 : (ushort)0;
        Holding[GoodweRegisterMap.ExportLimit] = limit;
        return this;
    }

    public LiveInverter Ems(ushort mode, ushort watts)
    {
        Holding[GoodweRegisterMap.EmsMode] = mode;
        Holding[GoodweRegisterMap.EmsPowerSet] = watts;
        return this;
    }

    public bool IsConnected => true;

    public Task ConnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task<ushort[]> ReadHoldingRegistersAsync(ushort startAddress, ushort numberOfPoints, CancellationToken cancellationToken = default)
    {
        if (ReadFailure is { } failure)
        {
            return Task.FromException<ushort[]>(failure);
        }

        return Task.FromResult(Enumerable.Range(startAddress, numberOfPoints)
            .Select(address => Holding.TryGetValue((ushort)address, out var value)
                ? value
                : throw new ModbusDeviceException(ModbusDeviceException.IllegalDataAddress, "illegal data address"))
            .ToArray());
    }

    public Task<ushort[]> ReadInputRegistersAsync(ushort startAddress, ushort numberOfPoints, CancellationToken cancellationToken = default) =>
        Task.FromException<ushort[]>(new ModbusDeviceException(ModbusDeviceException.IllegalDataAddress, "illegal data address"));

    public Task WriteSingleRegisterAsync(ushort address, ushort value, CancellationToken cancellationToken = default)
    {
        BeforeWrite?.Invoke(address);
        Holding[address] = value;
        Writes.Add($"{address}={value}");
        return Task.CompletedTask;
    }

    public Task WriteMultipleRegistersAsync(ushort startAddress, ushort[] values, CancellationToken cancellationToken = default)
    {
        BeforeWrite?.Invoke(startAddress);
        for (var i = 0; i < values.Length; i++)
        {
            Holding[(ushort)(startAddress + i)] = values[i];
        }

        Writes.Add($"{startAddress}={string.Join(",", values)}");
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>A store that keeps nothing: every write to it throws.</summary>
internal sealed class FailingStore : IDriverStateStore
{
    public string? Get(string key) => null;

    public void Set(string key, string? value) => throw new IOException("disk full");
}
