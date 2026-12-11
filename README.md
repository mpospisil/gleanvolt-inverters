# Gleanvolt inverter plugins

The solar inverter plugins for [Gleanvolt](https://github.com/mpospisil/gleanvolt), the solar EV-charging controller.
In Gleanvolt every inverter is a plugin: a small program for one inverter family, with its own page for the inverter's
address and settings, that connects to Gleanvolt and asks to be paired. Gleanvolt reads the inverter through it on every
poll and decides; the plugin reads the inverter, holds the home battery and switches grid export when Gleanvolt asks.
An inverter fix ships here, without a Gleanvolt release.

| Plugin | Inverters | Over | Image | Page |
|---|---|---|---|---|
| [solax-inverter](solax-inverter/README.md) | SolaX X1/X3 hybrid (Gen4 and later) | Modbus TCP | `ghcr.io/mpospisil/gleanvolt-plugin-solax-inverter` | 8107 |
| [huawei-inverter](huawei-inverter/README.md) | Huawei SUN2000 with a battery (expected, not verified) | Modbus TCP | `ghcr.io/mpospisil/gleanvolt-plugin-huawei-inverter` | 8108 |
| [goodwe-inverter](goodwe-inverter/README.md) | GoodWe ET hybrid with a battery (expected, not verified) | Modbus TCP | `ghcr.io/mpospisil/gleanvolt-plugin-goodwe-inverter` | 8109 |

Each is released on its own, by a tag `<name>-v<version>` such as `solax-inverter-v1.0.0`, through
[gleanvolt-plugin-release](https://github.com/mpospisil/gleanvolt-plugin-release), as an image (`linux/amd64`,
`linux/arm64`), a `.deb` (amd64, arm64) and a self-contained zip (`win-x64`, `linux-x64`, `linux-arm64`). Each
folder's README says how to run it. Gleanvolt 1.5 or later (inverter contract 1.0).

## What a plugin must never leave behind

What a plugin holds on the inverter ends on its own if Gleanvolt goes away. SolaX's battery hold is a timed command the
plugin stops renewing; Huawei's and GoodWe's are lasting settings the plugin writes back after 2 minutes without a
word from Gleanvolt and when it stops, and after a crash at its next start. A command Gleanvolt marks as dry run writes nothing.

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

With an AI agent (Claude Code, Codex, Cursor and others), the
[`gleanvolt-inverter-plugin`](https://github.com/mpospisil/gleanvolt/tree/main/skills/gleanvolt-inverter-plugin)
skill walks it through writing a plugin for your inverter, proving it on the device, and opening a pull request here.

By hand, start from a folder here and follow the
[Gleanvolt.Inverters.Hosting README](https://github.com/mpospisil/gleanvolt/blob/main/src/Gleanvolt.Inverters.Hosting/README.md).
The contract is in Gleanvolt's [docs/PROVIDERS.md](https://github.com/mpospisil/gleanvolt/blob/main/docs/PROVIDERS.md#the-inverter-kind).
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
  dotnet pack src/$p -c Release -p:Version=1.5.0-preview.3 -o ../gleanvolt-inverters/artifacts/feed
done
cd ../gleanvolt-inverters
NUGET_PACKAGES=$PWD/artifacts/packages dotnet test Gleanvolt.Inverters.slnx
```

Restore a local pack into a package folder of its own (`NUGET_PACKAGES`, git-ignored): in the shared cache it would
stand in for the released package of the same version long after that is on nuget.org.

MIT licensed; see `THIRD-PARTY-NOTICES.md` for what it builds on and the SolaX and GoodWe register maps' attribution.
