namespace Gleanvolt.Plugin.GoodweInverter;

/// <summary>
/// The GoodWe ET's registers the driver reads and writes, from evcc's <c>goodwe-hybrid.yaml</c> (MIT) and the
/// <c>goodwe</c> Python library's <c>et.py</c> (MIT), which agree on every one used here. Every one is a holding
/// register, and every 32-bit value is <b>high word first</b>. Not yet confirmed on a device: the signs below are the
/// sources' own, and a tester's snapshot settles them.
/// </summary>
public static class GoodweRegisterMap
{
    /// <summary>The ET's unit id on Modbus TCP (247, <c>0xF7</c>), in both sources.</summary>
    public const byte DefaultUnitId = 247;

    /// <summary>The device information block: Modbus protocol version, rated power, AC output type, serial, model, firmware.</summary>
    public const ushort DeviceInfoStart = 35000;

    /// <summary>How many registers the device information block takes (35000–35032).</summary>
    public const ushort DeviceInfoCount = 33;

    /// <summary>Rated power, uint16, watts (10000 on a GW10K-ET).</summary>
    public const ushort RatedPower = 35001;

    /// <summary>Serial number, ASCII, 8 registers (16 characters).</summary>
    public const ushort SerialNumber = 35003;

    /// <summary>How many registers <see cref="SerialNumber"/> takes.</summary>
    public const ushort SerialNumberCount = 8;

    /// <summary>Model name, ASCII, 5 registers (10 characters): <c>GW10K-ET</c>.</summary>
    public const ushort ModelName = 35011;

    /// <summary>How many registers <see cref="ModelName"/> takes.</summary>
    public const ushort ModelNameCount = 5;

    /// <summary>PV1 power, uint32, watts. PV2–PV4 follow every 4 registers (35109, 35113, 35117); unused ones read 0.</summary>
    public const ushort Pv1Power = 35105;

    /// <summary>How many MPPT inputs the block holds.</summary>
    public const int PvInputs = 4;

    /// <summary>The inverter's output on L1, int16, watts (35124 is reserved). L2 and L3 follow at 35130 and 35135.</summary>
    public const ushort OutputL1 = 35125;

    /// <summary>The inverter's output on L2, int16, watts.</summary>
    public const ushort OutputL2 = 35130;

    /// <summary>The inverter's output on L3, int16, watts.</summary>
    public const ushort OutputL3 = 35135;

    /// <summary>
    /// Battery power, int32, watts, <b>discharging positive</b> (the library adds it to PV for the house load; evcc's
    /// battery takes it as it is, and evcc counts discharge as positive).
    /// </summary>
    public const ushort BatteryPower = 35182;

    /// <summary>The runtime block one poll reads: PV1 through the battery power.</summary>
    public const ushort RuntimeBlockStart = Pv1Power;

    /// <summary>How many registers the runtime block takes.</summary>
    public const ushort RuntimeBlockCount = BatteryPower + 2 - Pv1Power;

    /// <summary>
    /// The smart meter's active power on L1, int32, watts; L2 and L3 follow at 36021 and 36023. <b>Export positive</b>:
    /// evcc reads it with a scale of -1 for its grid meter, which counts import as positive.
    /// </summary>
    public const ushort MeterPowerL1 = 36019;

    /// <summary>The smart meter's total active power, int32, watts, <b>export positive</b>.</summary>
    public const ushort MeterPowerTotal = 36025;

    /// <summary>The meter block one poll reads: L1 through the total.</summary>
    public const ushort MeterBlockStart = MeterPowerL1;

    /// <summary>How many registers the meter block takes.</summary>
    public const ushort MeterBlockCount = MeterPowerTotal + 2 - MeterPowerL1;

    /// <summary>The battery's state of charge, uint16, percent (battery 1; a second battery is at 39005).</summary>
    public const ushort BatterySoc = 37007;

    /// <summary>
    /// Whether the export limit applies, uint16: 0 off (export is not limited), 1 on. <b>A lasting setting.</b> evcc
    /// writes <see cref="ExportLimit"/> before switching this on, so the inverter never applies a stale limit.
    /// </summary>
    public const ushort ExportLimitEnabled = 47509;

    /// <summary>The export limit, uint16, watts. <b>A lasting setting</b>; it applies only while <see cref="ExportLimitEnabled"/> is 1.</summary>
    public const ushort ExportLimit = 47510;

    /// <summary>
    /// The EMS mode, uint16. 1 is Auto (self-use, the normal mode); 2 is "Charge PV": the battery only charges, from PV
    /// and from the grid up to <see cref="EmsPowerSet"/>, so with 0 it charges from PV only and never discharges. evcc
    /// holds the battery with 2 and 0. <b>A lasting setting.</b>
    /// </summary>
    public const ushort EmsMode = 47511;

    /// <summary>The EMS mode's power, uint16, watts. <b>A lasting setting.</b></summary>
    public const ushort EmsPowerSet = 47512;

    /// <summary>The EMS mode that holds the battery: charge from PV only.</summary>
    public const ushort EmsModeChargePv = 2;

    /// <summary>The settings block a snapshot reads: the export limit and its switch, the EMS mode and its power.</summary>
    public const ushort SettingsBlockStart = ExportLimitEnabled;

    /// <summary>How many registers the settings block takes.</summary>
    public const ushort SettingsBlockCount = EmsPowerSet + 1 - ExportLimitEnabled;
}
