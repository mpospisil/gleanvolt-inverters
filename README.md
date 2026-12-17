# Gleanvolt inverter plugins

[Gleanvolt](https://github.com/mpospisil/gleanvolt) charges an electric car from your own solar power. It talks to
your inverter through a **plugin**: a small program for one inverter family. The plugin reads the sun, the grid, the
home battery and its charge, and holds the battery or switches grid export when Gleanvolt asks. Gleanvolt does the
planning. This repository holds the inverter plugins, and an inverter fix ships here without a Gleanvolt release.

## The plugins

Each plugin's README is its setup page: the models, what to turn on in the inverter, and how to start the plugin.

| Plugin | Inverters | Status |
|---|---|---|
| [huawei-inverter](huawei-inverter/README.md) | Huawei SUN2000 hybrids with a LUNA2000 battery, also behind an EMMA | Expected, not yet run on a device |
| [solax-inverter](solax-inverter/README.md) | SolaX X1/X3 hybrids (Gen4 and later), and the same inverters sold as Tigo, Qcells and Dražice | **Verified** on the X3-HYB-G4 PRO; the others expected |

**Verified** means run on a real installation; **expected** means built from the manufacturer's documentation and
not yet run on one.

## Plugins by other authors

| Plugin | Inverters | Repository |
|---|---|---|

None yet. Wrote one in your own repository? [Open an issue](https://github.com/mpospisil/gleanvolt-inverters/issues)
to have it listed here.

## Your inverter isn't here?

You can add it. With an AI agent such as Claude Code, the
[gleanvolt-inverter-plugin](https://github.com/mpospisil/gleanvolt/blob/main/skills/gleanvolt-inverter-plugin/SKILL.md)
skill writes the plugin with you and tests it on your inverter. In .NET, start from the plugin here that is closest
to yours. Either way, [Add your own device](https://mpospisil.github.io/gleanvolt/latest/en/devices/add-your-own/) in
Gleanvolt's manual has the steps. Then hand it in as a pull request here: it is reviewed and released with the others.

## Releases

Each plugin is released on its own, by a tag `<name>-v<version>` such as `solax-inverter-v1.0.0`, through
[gleanvolt-plugin-release](https://github.com/mpospisil/gleanvolt-plugin-release), as an image (`linux/amd64`,
`linux/arm64`), a `.deb` (amd64, arm64) and a self-contained zip (`win-x64`, `linux-x64`, `linux-arm64`). Gleanvolt
1.5 or later (inverter contract 1.0).

| Plugin | Image | Page |
|---|---|---|
| huawei-inverter | `ghcr.io/mpospisil/gleanvolt-plugin-huawei-inverter` | 8108 |
| solax-inverter | `ghcr.io/mpospisil/gleanvolt-plugin-solax-inverter` | 8107 |

## What a plugin must never leave behind

What a plugin holds on the inverter ends on its own if Gleanvolt goes away. SolaX's battery hold is a timed command the
plugin stops renewing; Huawei's is a lasting limit the plugin writes back after 2 minutes without a word from
Gleanvolt and when it stops, and after a crash at its next start. A command Gleanvolt marks as dry run writes nothing.

## Layout: a solution per inverter

```
solax-inverter/
  Gleanvolt.Plugin.SolaxInverter.slnx
  README.md
  src/Gleanvolt.Plugin.SolaxInverter/      the plugin: Program.cs, its inverter, the driver, Pages/
  tests/Gleanvolt.Plugin.SolaxInverter.Tests/
```

An inverter references only packages from nuget.org: `Gleanvolt.Inverters.Hosting` (the host, the page, the settings,
the state store, the search, the snapshot, the recording) and, for its tests, `Gleanvolt.Providers.Testing`
(`InverterPluginHarness`, `FakeModbusServer`, `ReplayModbusClient`). Nothing is shared between the folders but
`Directory.Build.props`, `Directory.Build.targets` and `NuGet.config`, so either can be lifted into a repository of its
own unchanged.

## Your own inverter, in your own repository

Start from a folder here and follow the
[Gleanvolt.Inverters.Hosting README](https://github.com/mpospisil/gleanvolt/blob/main/src/Gleanvolt.Inverters.Hosting/README.md).
The contract is in Gleanvolt's [Writing a plugin](https://github.com/mpospisil/gleanvolt/blob/main/docs/WRITING_A_PLUGIN.md#the-inverter-kind).
An inverter worth having here is welcome as a pull request.

## Building

```sh
dotnet test solax-inverter/Gleanvolt.Plugin.SolaxInverter.slnx     # one inverter
dotnet test Gleanvolt.Inverters.slnx                               # every inverter
```

The packages come from nuget.org (`GleanvoltSdkVersion` in `Directory.Build.props`). To build against ones not released
yet, pack them from Gleanvolt's source into `artifacts/feed/`, which `NuGet.config` also reads:

```sh
cd ../gleanvolt
for p in Gleanvolt.Modbus Gleanvolt.Providers.Contracts Gleanvolt.Providers.Client Gleanvolt.Providers.Server \
         Gleanvolt.Providers.Testing Gleanvolt.Plugins.Hosting Gleanvolt.Devices.Hosting Gleanvolt.Inverters.Hosting; do
  dotnet pack src/$p -c Release -p:Version=1.5.1-preview.1 -o ../gleanvolt-inverters/artifacts/feed
done
cd ../gleanvolt-inverters
NUGET_PACKAGES=$PWD/artifacts/packages dotnet test Gleanvolt.Inverters.slnx
```

Restore a local pack into a package folder of its own (`NUGET_PACKAGES`, git-ignored): in the shared cache it would
stand in for the released package of the same version long after that is on nuget.org.

MIT licensed; see `THIRD-PARTY-NOTICES.md` for what it builds on and the SolaX register map's attribution.
