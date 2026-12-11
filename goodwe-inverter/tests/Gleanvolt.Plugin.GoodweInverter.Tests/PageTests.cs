using Bunit;
using Gleanvolt.Inverters;
using Gleanvolt.Plugin.GoodweInverter.Pages;
using Gleanvolt.Plugins;
using Gleanvolt.Providers.Client;
using Gleanvolt.Providers.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Gleanvolt.Plugin.GoodweInverter.Tests;

/// <summary>The plugin's page, once paired: "expected, not verified", the model, the topology, the address and the search.</summary>
public sealed class PageTests : IAsyncLifetime
{
    private readonly FakeModbusServer _box = new();
    private InverterPluginHarness _harness = null!;

    public Task InitializeAsync()
    {
        _harness = new InverterPluginHarness(GoodweInverterTests.Plugin, new Dictionary<string, string?> { ["GoodweInverter:Host"] = $"127.0.0.1:{_box.Port}", ["GoodweInverter:UnitId"] = "247" });
        GoodweInverterTests.Load(_box, "goodwe-battery-charging.json");
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _harness.DisposeAsync();
        await _box.DisposeAsync();
    }

    [Fact]
    public async Task The_page_says_it_is_not_verified_and_shows_the_model_and_unit_247()
    {
        var modbus = _harness.Modbus();
        var goodwe = new GoodweInverter(modbus, _harness.Settings, _harness.State, TimeProvider.System, NullLoggerFactory.Instance);
        await _harness.ConnectAsync(goodwe);
        await goodwe.ReadAsync(CancellationToken.None);

        await using var context = new BunitContext();
        context.Services.AddSingleton(GoodweInverterTests.Plugin);
        context.Services.AddSingleton(goodwe);
        context.Services.AddSingleton<PluginInverter>(goodwe);
        context.Services.AddSingleton(_harness.Settings);
        context.Services.AddSingleton(new GoodweSearch(modbus));
        context.Services.AddSingleton(_harness.Recorder);
        context.Services.AddSingleton(_harness.Connection!);
        context.Services.AddSingleton(new ProviderCredentials(Options.Create(new ProviderOptions()), _harness.Files));
        context.Services.AddSingleton(TimeProvider.System);

        var page = context.Render<Home>();

        Assert.Contains("not verified", page.Find("#not-verified").TextContent, StringComparison.Ordinal);
        Assert.Equal("GW10K-ET", page.Find("#model").TextContent);
        Assert.NotNull(page.Find("#address-section"));
        Assert.NotNull(page.Find("#search-section"));
        Assert.Equal("247", page.Find("#unit-id").GetAttribute("placeholder"));
    }
}
