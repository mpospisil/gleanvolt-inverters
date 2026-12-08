# SolaX inverter for Gleanvolt

SolaX's hybrid inverters, over Modbus TCP. An inverter plugin for [Gleanvolt](https://github.com/mpospisil/gleanvolt):
it reads the sun, the grid meter, the battery and its state of charge for Gleanvolt, holds the battery when Gleanvolt
asks, and switches grid export. MIT.

**The reference inverter.** Gleanvolt's built-in driver has run an X3-HYB-G4 PRO since 1.0; this plugin is that
driver, ported. A command Gleanvolt sends in dry run writes nothing to the inverter.

## Models

The model comes from the serial number's prefix (the same table as the
[homeassistant-solax-modbus](https://github.com/wills106/homeassistant-solax-modbus) integration).

| Model | Family | Status |
|---|---|---|
| X3-HYB-G4 PRO | GEN6 hybrid | **Verified** on the reference installation |
| X3-Hybrid G4, X1-Hybrid G4, TIGO TSI X3 | GEN4 hybrid | Expected: the same registers |
| X1-IES, X3-IES, X3-Ultra, X3-Aelio | GEN5 hybrid | Expected |
| X1-VAST | GEN6 hybrid | Expected |
| X1-Hybrid G2, X1/X3-Hybrid G3 | GEN2/3 hybrid | Readings only: the battery hold doesn't exist on these |
| AC, RetroFit and Fit models | | Not supported |

"Expected" means nobody has run it on one yet. A register snapshot from yours (on the plugin's page) helps make it
verified.

## Before you start

- **Modbus TCP on** in the inverter's settings (or its dongle's), on port 502, unit 1 by default.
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
