using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Gleanvolt.Devices.Hosting;
using Gleanvolt.Modbus;

namespace Gleanvolt.Plugin.GoodweInverter;

/// <summary>How the plugin's settings tune the driver.</summary>
public sealed class GoodweOptions
{
    /// <summary>The shortest time between switching export off and switching it off again.</summary>
    public TimeSpan ExportOffSpacing { get; init; } = TimeSpan.FromMinutes(1);
}

/// <summary>
/// A GoodWe ET hybrid (and the EH, BH and BT that share its registers) with a battery and GoodWe's smart meter, over
/// Modbus TCP through a WiFi/LAN Kit-20 or LAN Kit, on unit 247. Expected, not verified on hardware until a tester's
/// snapshots confirm the signs (<see cref="GoodweRegisterMap"/>).
///
/// <para>Three reads a poll: the runtime block (PV, the inverter's output per phase, the battery's power), the meter
/// block, and the state of charge. The grid is the smart meter's: the inverter's own "active power" (35140) sees only
/// its output, not the house.</para>
/// </summary>
public sealed class GoodweEtDriver
{
    /// <summary>The driver id.</summary>
    public const string DriverId = "goodwe";

    /// <summary>What every GoodWe model name starts with.</summary>
    public const string ModelPrefix = "GW";

    private readonly IModbusClient _client;

    /// <param name="client">The inverter's client, owned by the host, on the inverter's unit id.</param>
    /// <param name="state">Where the hold and export control keep what they overwrote. Null keeps it in memory only.</param>
    /// <param name="loggers">For the driver's log. Null logs nothing.</param>
    /// <param name="options">Null is the defaults.</param>
    /// <param name="time">The hold's clock. Null is the system clock.</param>
    public GoodweEtDriver(
        IModbusClient client,
        IDriverStateStore? state = null,
        ILoggerFactory? loggers = null,
        GoodweOptions? options = null,
        TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        loggers ??= NullLoggerFactory.Instance;
        state ??= new InMemoryDriverStateStore();
        options ??= new GoodweOptions();
        _client = client;
        BatteryHold = new GoodweBatteryHold(client, state, loggers.CreateLogger<GoodweBatteryHold>(), time);
        ExportControl = new GoodweExportControl(client, state, loggers.CreateLogger<GoodweExportControl>(), options.ExportOffSpacing);
    }

    /// <summary>The battery hold (<see cref="GoodweBatteryHold"/>).</summary>
    public GoodweBatteryHold BatteryHold { get; }

    /// <summary>Export control (<see cref="GoodweExportControl"/>).</summary>
    public GoodweExportControl ExportControl { get; }

    /// <summary>
    /// What the driver reads, with the neighbours a tester's snapshot needs to settle the open questions: the device
    /// information (model, rated power, firmware), the whole runtime block (the inverter's own grid figures beside the
    /// meter's, the battery's mode, the work mode), the meter block, the battery management block, the work mode setting
    /// and the export and EMS settings. The serial number is removed whole: the model name already says what the device is.
    /// </summary>
    public static RegisterSnapshotSpec Snapshot { get; } = new(
        [
            new RegisterRange(RegisterTable.Holding, GoodweRegisterMap.DeviceInfoStart, GoodweRegisterMap.DeviceInfoCount),
            new RegisterRange(RegisterTable.Holding, 35100, 125),
            new RegisterRange(RegisterTable.Holding, 36000, 45),
            new RegisterRange(RegisterTable.Holding, 37000, 24),
            new RegisterRange(RegisterTable.Holding, 47000, 1),
            new RegisterRange(RegisterTable.Holding, GoodweRegisterMap.SettingsBlockStart, GoodweRegisterMap.SettingsBlockCount),
        ],
        SerialNumber: new RegisterRange(RegisterTable.Holding, GoodweRegisterMap.SerialNumber, GoodweRegisterMap.SerialNumberCount),
        SerialPrefixLength: 0);

    /// <summary>The model name, as the inverter reports it (<c>GW10K-ET</c>).</summary>
    public async Task<string> ReadModelNameAsync(CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken).ConfigureAwait(false);
        return DecodeString(await _client.ReadHoldingRegistersAsync(
            GoodweRegisterMap.ModelName, GoodweRegisterMap.ModelNameCount, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>Three reads: the runtime block, the meter block, the state of charge.</summary>
    public async Task<DriverReading> ReadAsync(CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken).ConfigureAwait(false);

        var runtime = await _client.ReadHoldingRegistersAsync(
            GoodweRegisterMap.RuntimeBlockStart, GoodweRegisterMap.RuntimeBlockCount, cancellationToken).ConfigureAwait(false);
        var meter = await _client.ReadHoldingRegistersAsync(
            GoodweRegisterMap.MeterBlockStart, GoodweRegisterMap.MeterBlockCount, cancellationToken).ConfigureAwait(false);
        var soc = await _client.ReadHoldingRegistersAsync(GoodweRegisterMap.BatterySoc, 1, cancellationToken).ConfigureAwait(false);

        return Decode(runtime, meter, soc[0]);
    }

    /// <summary>
    /// The model name, then the state of charge. Recognised when the name is a GoodWe's and the state of charge is a
    /// percentage. A device that keeps nothing at the model name's address is no GoodWe, and its refusal propagates.
    /// </summary>
    public async Task<InverterProbeResult> ProbeAsync(CancellationToken cancellationToken = default)
    {
        var name = await ReadModelNameAsync(cancellationToken).ConfigureAwait(false);
        if (!IsGoodwe(name))
        {
            return new InverterProbeResult(false, 0);
        }

        var soc = (await _client.ReadHoldingRegistersAsync(GoodweRegisterMap.BatterySoc, 1, cancellationToken).ConfigureAwait(false))[0];
        return new InverterProbeResult(soc <= 100, soc);
    }

    /// <summary>Whether <paramref name="modelName"/> is a GoodWe's.</summary>
    public static bool IsGoodwe(string modelName) =>
        modelName.StartsWith(ModelPrefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The three reads of a poll, in the contract's units and signs. Pure, so the decoding is tested without a device.
    ///
    /// <para>PV is the sum of the four MPPT inputs; an input the model doesn't have reads 0, and an all-ones value (what
    /// some firmware reports for one) counts as 0. The meter and the battery both count the other way round from the
    /// contract (export positive, discharging positive), so both are negated.</para>
    /// </summary>
    /// <param name="runtime">The runtime block, from <see cref="GoodweRegisterMap.RuntimeBlockStart"/>.</param>
    /// <param name="meter">The meter block, from <see cref="GoodweRegisterMap.MeterBlockStart"/>.</param>
    /// <param name="soc">The register at <see cref="GoodweRegisterMap.BatterySoc"/>.</param>
    public static DriverReading Decode(ushort[] runtime, ushort[] meter, ushort soc)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(meter);

        static int At(ushort address) => address - GoodweRegisterMap.RuntimeBlockStart;

        double pv = 0;
        for (var input = 0; input < GoodweRegisterMap.PvInputs; input++)
        {
            var watts = UInt32(runtime, At((ushort)(GoodweRegisterMap.Pv1Power + (4 * input))));
            pv += watts == uint.MaxValue ? 0 : watts;
        }

        var phases = new PhaseWatts(
            (short)runtime[At(GoodweRegisterMap.OutputL1)],
            (short)runtime[At(GoodweRegisterMap.OutputL2)],
            (short)runtime[At(GoodweRegisterMap.OutputL3)]);

        return new DriverReading(
            PvWatts: pv,
            GridWatts: -(double)Int32(meter, GoodweRegisterMap.MeterPowerTotal - GoodweRegisterMap.MeterBlockStart),
            BatteryWatts: -(double)Int32(runtime, At(GoodweRegisterMap.BatteryPower)),
            BatterySocPercent: soc,
            InverterOutputPerPhase: phases);
    }

    /// <summary>ASCII, two characters to a register, high byte first, up to the first NUL.</summary>
    public static string DecodeString(ushort[] registers)
    {
        ArgumentNullException.ThrowIfNull(registers);

        var bytes = registers.SelectMany(register => new[] { (byte)(register >> 8), (byte)register }).ToArray();
        var end = Array.IndexOf(bytes, (byte)0);
        return Encoding.ASCII.GetString(bytes, 0, end < 0 ? bytes.Length : end).Trim();
    }

    private static uint UInt32(ushort[] registers, int offset) => ((uint)registers[offset] << 16) | registers[offset + 1];

    private static int Int32(ushort[] registers, int offset) => unchecked((int)UInt32(registers, offset));

    private async Task EnsureConnectedAsync(CancellationToken cancellationToken)
    {
        if (!_client.IsConnected)
        {
            await _client.ConnectAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
