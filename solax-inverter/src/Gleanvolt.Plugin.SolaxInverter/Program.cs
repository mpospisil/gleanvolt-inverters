using Gleanvolt.Inverters;
using Gleanvolt.Plugin.SolaxInverter;

// SolaX's hybrid inverters as a Gleanvolt inverter plugin. See README.md.

var plugin = new PluginInfo("solax-inverter", SolaxInverter.DeviceName, "SolaxInverter", Port: 8107, DefaultDevicePort: SolaxSearch.Port);
var builder = PluginHost.CreateBuilder<SolaxInverter>(args, plugin);

// SolaX's protocol asks for a pause between instructions: 250 ms, as Gleanvolt's built-in driver used.
builder.Services.AddSingleton(provider =>
{
    var settings = provider.GetRequiredService<PluginSettings>();
    return new ModbusDevice(
        settings.Address,
        settings.UnitId,
        defaultPort: SolaxSearch.Port,
        defaultUnitId: 1,
        TimeSpan.FromMilliseconds(250),
        provider.GetRequiredService<DeviceRecorder>(),
        provider.GetRequiredService<ILogger<ModbusDevice>>());
});
builder.Services.AddSingleton<SolaxSearch>();
builder.Services.AddSingleton<IRegisterSnapshotSource>(provider => provider.GetRequiredService<SolaxInverter>());

PluginHost.Build(builder).Run();
