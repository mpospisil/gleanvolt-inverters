# SolaX inverter for Gleanvolt

SolaX's hybrid inverters, over Modbus TCP. An inverter plugin for [Gleanvolt](https://github.com/mpospisil/gleanvolt):
it reads the sun, the grid meter, the battery and its state of charge for Gleanvolt, holds the battery when Gleanvolt
asks, and switches grid export. MIT.

**The reference inverter.** Gleanvolt's built-in driver has run an X3-HYB-G4 PRO since 1.0; this plugin is that
driver, ported. A command Gleanvolt sends in dry run writes nothing to the inverter.

## Models

The plugin's search names the model by the serial number's prefix (the same table as the
[homeassistant-solax-modbus](https://github.com/wills106/homeassistant-solax-modbus) integration).

| Model | Family | Serial prefix | Status | Battery hold | Limits |
|---|---|---|---|---|---|
| [X3-HYB-G4 PRO](https://www.solaxpower.com/our-products/x3-hyb-g4-pro.html) | GEN6 hybrid | `10K` | **Verified** on the reference installation | **Verified** | — |
| [X3-Hybrid G4](https://www.solaxpower.com/our-products/x3-hybrid-g4.html) | GEN4 hybrid | `H34` | Expected | Supported upstream | — |
| [X1-Hybrid G4](https://www.solaxpower.com/our-products/x1-hybrid-g4.html) | GEN4 hybrid | `H43`, `H44`, `H450`, `H460`, `H475` | Expected | Supported upstream | [3](#3-single-phase-x1-models) |
| [X1-IES](https://www.solaxpower.com/our-products/x1-ies.html) | GEN5 hybrid | `H53`, `H55`, `H56`, `H58` | Expected | Supported upstream | [1](#1-only-pv-inputs-1-and-2-are-read) on 5–8 kW |
| [X3-IES](https://www.solaxpower.com/our-products/x3-ies.html) | GEN5 hybrid | `H35…`, `P35…` | Expected | Supported upstream | — |
| [X3-Ultra](https://www.solaxpower.com/our-products/x3-ultra.html) | GEN5 hybrid | `H3B…` | Expected | Supported upstream | [1](#1-only-pv-inputs-1-and-2-are-read) on some sizes, [2](#2-only-battery-1-is-read) |
| [X3-Aelio](https://www.solaxpower.com/our-products/x3-aelio-hybrid-inverter.html) | GEN5 hybrid | `8021` | Expected | Supported upstream | [1](#1-only-pv-inputs-1-and-2-are-read) |
| [X1-VAST](https://www.solaxpower.com/our-products/x1-vast.html) | GEN6 hybrid | `10M` | Expected | Untested anywhere | [1](#1-only-pv-inputs-1-and-2-are-read), [3](#3-single-phase-x1-models) |
| X1-Hybrid G2 (SK-TL, SK-SU) | GEN2 hybrid | `L30`, `U30`, `L37`, `U37`, `L50`, `U50` | Readings only | None | — |
| X1-Hybrid G3, X3-Hybrid G3 | GEN3 hybrid | `H1E`, `H1I`, `HCC`, `HUE`, `XRE`; `H3DE`, `H3E`, `H3LE`, `H3PE`, `H3UE` | Readings only | None | — |

"Expected" means the same registers by the documentation, and nobody has run it on one yet. A register snapshot
from yours (on the plugin's page) helps make it verified. On GEN2 and GEN3 leave Gleanvolt's battery hold off: the
hold's registers don't exist there.

The hold on the X3-HYB-G4 PRO is this project's own evidence. The upstream integration doesn't enable it for GEN6
([discussion #1776](https://github.com/wills106/homeassistant-solax-modbus/discussions/1776)); another firmware may
behave differently.

**Not supported:** AC-coupled, RetroFit and Fit models (no DC PV input, so solar reads 0); PV-only inverters
(X1-Boost, X1-Mini, X1-Air, X1-SMART-G2, X3-MIC); and lines with their own register maps (X3-MEGA / FORTH G2,
A1-Hybrid, J1-Hybrid, X1-Hybrid-LV, X1-Lite-LV).

### The same inverter under another name

| Sold as | Is | Status |
|---|---|---|
| [Tigo TSI X3](https://www.tigoenergy.com/ei-residential-solution-eu) | SolaX X3-Hybrid G4 (`H31`) | Expected |
| [Qcells Q.VOLT HYB-G3-3P](https://www.qcells.com/) | a SolaX GEN4 hybrid | Expected |
| Dražice IN.HYBRID COMPACT PRO 5–15 kW | SolaX X3-HYB-G4 PRO, by its datasheet | Expected |
| Dražice IN.HYBRID COMPACT S 15–30 kW | SolaX X3-Ultra, by its datasheet | Expected — limits 1, 2 |
| Dražice IN.HYBRID COMPACT M 50/60 kW | SolaX X3-Aelio, by its datasheet | Expected — limit 1 |
| Dražice IN.HYBRID COMPACT (earlier `-D`/`-M`) | SolaX X3-Hybrid G4 | Expected |

Dražice doesn't say its units are SolaX hardware, and whether Modbus TCP is open on them is unknown. If the plugin's
search doesn't name the unit by a SolaX serial prefix, it runs firmware nobody here knows. Dražice's grid-tied
inverters (IN.ENTITY, IN.COMPACT, IN.One) have no battery and are not supported.

### Limits

#### 1. Only PV inputs 1 and 2 are read

PV power comes from `0x0A` and `0x0B`. On a model with three or more MPPT inputs, power on input 3 and above is
missing from solar and from house load. Strings wired only to inputs 1 and 2 are unaffected.

#### 2. Only battery 1 is read

On GEN5 and GEN6 a second battery (possible on the X3-Ultra) is not counted.

#### 3. Single-phase (X1) models

The inverter is read in one request from `0x00` to `0x74`. The per-phase registers at the end exist only on
three-phase models, so a single-phase inverter might refuse the whole block. Untested.

## Before you start

- **Modbus TCP on** in the inverter's settings (or its dongle's), on port 502, unit 1 by default. Where the setting
  is depends on the model and its firmware; it may be behind an installer password, so ask your installer.
- **Only one program controls it.** Switch off Home Assistant's SolaX integration, evcc or anything else that talks
  Modbus to the inverter: some dongles accept only one connection, and the plugin keeps its open.
- **A way onto the network.** G2 and G3 hybrids have Ethernet built in. G4 and later need the LAN port or a
  **Pocket WiFi 3.0 or newer** dongle: **PocketLAN doesn't provide Modbus**. An RS485-only unit works through an
  RS485-to-Ethernet gateway set up as a Modbus TCP server on port 502.
- A **fixed address** in your router.
- **Gleanvolt 1.5** or later, which reads its inverter only through a plugin.

## Run it

### Docker (Linux, a Raspberry Pi, a NAS)

```sh
docker run -d --name gleanvolt-plugin-solax-inverter --restart unless-stopped --network host \
  -v gleanvolt-plugin-solax-inverter:/data \
  -e Gleanvolt__Endpoint=http://localhost:8090 \
  ghcr.io/mpospisil/gleanvolt-plugin-solax-inverter:latest
```

`--network host` lets the plugin reach the inverter on your LAN and puts its page on port 8107. Run it on the same
machine as Gleanvolt, or set `Gleanvolt__Endpoint` to Gleanvolt's address and `Gleanvolt__PageUrl` to the page's
address as your browser reaches it (`http://<this machine>:8107/`).

### From the source

```sh
dotnet run --project src/Gleanvolt.Plugin.SolaxInverter -- --Gleanvolt:Endpoint=http://localhost:8090
```

## Set it up

1. Start the plugin, then accept it in Gleanvolt: **Settings → Plugins** lists it as asking to be paired. Press
   **Accept**. The **Inverter** row then shows connected, with an **Open** link to this plugin's page.
2. On the page, **Find the inverter** searches your network, or type its address, port and unit id, then
   **Save and check**.
3. Gleanvolt's Overview shows the readings from the next poll.

## What it does to the inverter

- **The battery hold** is SolaX's Modbus power control: a timed command the inverter ends by itself. The plugin
  renews it while Gleanvolt holds the battery. If Gleanvolt or the plugin stops, nothing renews it, and the inverter
  returns to its own work mode within one command duration (60 s).
- **Export off** writes the export limit as 0. It is a lasting setting, so the plugin keeps a note in its data
  directory that the zero is its own. A restarted plugin still knows, and Gleanvolt's next command writes the
  maximum back. Going quiet leaves export as it is.
- **Reading and searching** write nothing.

## Settings

Under the `SolaxInverter` section (`SolaxInverter__Host` as an environment variable), or saved on the page:

| Setting | Default | |
|---|---|---|
| `Host` | | The inverter's `address:port`. The page saves it. |
| `UnitId` | 1 | The Modbus unit id. The page saves it. |
| `HoldCommandDuration` | 60 | Seconds one hold command lasts; it is renewed at half. Read at start. |
| `HoldRetargetThreshold` | 100 | Watts the hold's target may move before it is re-commanded. Read at start. |
| `ExportOffSpacing` | 60 | Seconds between one export switch-off and the next. Read at start. |
