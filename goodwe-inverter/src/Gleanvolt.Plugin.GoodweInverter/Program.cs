using Gleanvolt.Inverters;
using Gleanvolt.Plugin.GoodweInverter;

// GoodWe's ET hybrid inverters as a Gleanvolt inverter plugin. Expected, not verified on hardware. See README.md.

var plugin = new PluginInfo("goodwe-inverter", GoodweInverter.DeviceName, "GoodweInverter", Port: 8109, DefaultDevicePort: GoodweSearch.Port);
var builder = PluginHost.CreateBuilder<GoodweInverter>(args, plugin);

// The Kit-20 dongle forwards to the inverter over its RS485 link: a pause between requests, as evcc's GoodWe templates
// keep (100 ms), doubled to be safe until a tester's recording says otherwise.
builder.Services.AddSingleton(provider =>
{
    var settings = provider.GetRequiredService<PluginSettings>();
    return new ModbusDevice(
        settings.Address,
        settings.UnitId,
        defaultPort: GoodweSearch.Port,
        defaultUnitId: GoodweRegisterMap.DefaultUnitId,
        TimeSpan.FromMilliseconds(200),
        provider.GetRequiredService<DeviceRecorder>(),
        provider.GetRequiredService<ILogger<ModbusDevice>>());
});
builder.Services.AddSingleton<GoodweSearch>();
builder.Services.AddSingleton<IRegisterSnapshotSource>(provider => provider.GetRequiredService<GoodweInverter>());

PluginHost.Build(builder).Run();
