using Bunit;
using Gleanvolt.Devices.Hosting;
using Gleanvolt.Inverters;
using Gleanvolt.Plugin.SolaxInverter.Pages;
using Gleanvolt.Plugins;
using Gleanvolt.Providers.Client;
using Gleanvolt.Providers.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Gleanvolt.Plugin.SolaxInverter.Tests;

/// <summary>The plugin's page, once paired: the frame, the model, the address and the search.</summary>
public sealed class PageTests : IAsyncLifetime
{
    private readonly FakeModbusServer _box = new();
    private InverterPluginHarness _harness = null!;

    public Task InitializeAsync()
    {
        _harness = new InverterPluginHarness(SolaxInverterTests.Plugin, new Dictionary<string, string?> { ["SolaxInverter:Host"] = $"127.0.0.1:{_box.Port}" });
        SolaxInverterTests.Fill(_box);
        _box.Input[(ushort)InverterRegister.BatteryCapacity] = 63;
        SolaxInverterTests.Serial(_box, "H34A2B3C4D5E6F");
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _harness.DisposeAsync();
        await _box.DisposeAsync();
    }

    [Fact]
    public async Task The_page_shows_the_model_the_address_and_the_search()
    {
        var modbus = _harness.Modbus();
        var solax = new SolaxInverter(modbus, _harness.Settings, _harness.State, TimeProvider.System, NullLoggerFactory.Instance);
        await _harness.ConnectAsync(solax);
        await solax.ReadAsync(CancellationToken.None);

        await using var context = new BunitContext();
        context.Services.AddSingleton(SolaxInverterTests.Plugin);
        context.Services.AddSingleton(solax);
        context.Services.AddSingleton<PluginInverter>(solax);
        context.Services.AddSingleton(_harness.Settings);
        context.Services.AddSingleton(new SolaxSearch(modbus));
        context.Services.AddSingleton(_harness.Recorder);
        context.Services.AddSingleton(_harness.Connection!);
        context.Services.AddSingleton(new ProviderCredentials(Options.Create(new ProviderOptions()), _harness.Files));
        context.Services.AddSingleton(TimeProvider.System);

        var page = context.Render<Home>();

        Assert.Contains("X3-Hybrid G4", page.Find("#model").TextContent, StringComparison.Ordinal);
        Assert.NotNull(page.Find("#address-section"));
        Assert.NotNull(page.Find("#search-section"));
        Assert.NotNull(page.Find("#unit-id"));
        Assert.Contains("63", page.Markup, StringComparison.Ordinal);
    }
}
