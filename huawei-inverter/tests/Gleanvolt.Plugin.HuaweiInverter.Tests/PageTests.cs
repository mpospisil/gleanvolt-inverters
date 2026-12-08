using Bunit;
using Gleanvolt.Inverters;
using Gleanvolt.Plugin.HuaweiInverter.Pages;
using Gleanvolt.Plugins;
using Gleanvolt.Providers.Client;
using Gleanvolt.Providers.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Gleanvolt.Plugin.HuaweiInverter.Tests;

/// <summary>The plugin's page, once paired: "expected, not verified", the model, the topology, the address and the search.</summary>
public sealed class PageTests : IAsyncLifetime
{
    private readonly FakeModbusServer _box = new();
    private InverterPluginHarness _harness = null!;

    public Task InitializeAsync()
    {
        _harness = new InverterPluginHarness(HuaweiInverterTests.Plugin, new Dictionary<string, string?> { ["HuaweiInverter:Host"] = $"127.0.0.1:{_box.Port}" });
        HuaweiInverterTests.Load(_box, "huawei-battery-charging.json");
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _harness.DisposeAsync();
        await _box.DisposeAsync();
    }

    [Fact]
    public async Task The_page_says_it_is_not_verified_and_shows_the_model_and_the_topology()
    {
        var modbus = _harness.Modbus();
        var huawei = new HuaweiInverter(modbus, _harness.Settings, _harness.State, TimeProvider.System, NullLoggerFactory.Instance);
        await _harness.ConnectAsync(huawei);
        await huawei.ReadAsync(CancellationToken.None);

        await using var context = new BunitContext();
        context.Services.AddSingleton(HuaweiInverterTests.Plugin);
        context.Services.AddSingleton(huawei);
        context.Services.AddSingleton<PluginInverter>(huawei);
        context.Services.AddSingleton(_harness.Settings);
        context.Services.AddSingleton(new HuaweiSearch(modbus));
        context.Services.AddSingleton(_harness.Recorder);
        context.Services.AddSingleton(_harness.Connection!);
        context.Services.AddSingleton(new ProviderCredentials(Options.Create(new ProviderOptions()), _harness.Files));
        context.Services.AddSingleton(TimeProvider.System);

        var page = context.Render<Home>();

        Assert.Contains("not verified", page.Find("#not-verified").TextContent, StringComparison.Ordinal);
        Assert.StartsWith("SUN2000", page.Find("#model").TextContent, StringComparison.Ordinal);
        Assert.Equal("dongle", page.Find("#topology").GetAttribute("value"));
        Assert.NotNull(page.Find("#address-section"));
        Assert.NotNull(page.Find("#search-section"));

        page.Find("#topology").Change("emma");
        Assert.Equal("emma", _harness.Settings.Get("topology").Current);
    }
}
