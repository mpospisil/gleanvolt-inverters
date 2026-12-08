using Gleanvolt.Inverters;
using Gleanvolt.Plugin.HuaweiInverter;

// Huawei's SUN2000 hybrid inverters as a Gleanvolt inverter plugin. Expected, not verified on hardware. See README.md.

var plugin = new PluginInfo("huawei-inverter", "Huawei SUN2000 inverter", "HuaweiInverter", Port: 8108, DefaultDevicePort: HuaweiSearch.Port);
var builder = PluginHost.CreateBuilder<HuaweiInverter>(args, plugin);

// The SDongle forwards one request at a time and answers "busy" to the next: a full second between requests. After a
// failed connect, 5 s before the next: it takes few clients and doesn't recover while it is reconnected to every poll.
builder.Services.AddSingleton(provider =>
{
    var settings = provider.GetRequiredService<PluginSettings>();
    return new ModbusDevice(
        settings.Address,
        settings.UnitId,
        defaultPort: HuaweiSearch.Port,
        defaultUnitId: 1,
        TimeSpan.FromSeconds(1),
        provider.GetRequiredService<DeviceRecorder>(),
        provider.GetRequiredService<ILogger<ModbusDevice>>(),
        reconnectBackoff: TimeSpan.FromSeconds(5));
});
builder.Services.AddSingleton<HuaweiSearch>();
builder.Services.AddSingleton<IRegisterSnapshotSource>(provider => provider.GetRequiredService<HuaweiInverter>());

PluginHost.Build(builder).Run();
