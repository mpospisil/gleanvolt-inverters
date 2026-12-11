# GoodWe ET inverter for Gleanvolt

GoodWe's ET hybrid inverters with a battery and GoodWe's smart meter, over Modbus TCP, through a WiFi/LAN Kit-20 or
LAN Kit. An inverter plugin for [Gleanvolt](https://github.com/mpospisil/gleanvolt): it reads the sun, the grid meter,
the battery and its state of charge for Gleanvolt, holds the battery and switches grid export when Gleanvolt asks. MIT.

> **Expected, not verified on hardware.** This plugin follows the GoodWe ET registers that evcc and the `goodwe`
> library use, and nobody has run it on an ET yet. Run Gleanvolt in dry run first. A register snapshot from yours,
> from the plugin's page, is what makes it verified.

## Models

The GoodWe ET family (GW5K-ET to GW10K-ET, three-phase), with a battery and a GoodWe smart meter. The EH, BH and BT
share the ET's registers in both sources and are expected to work too. Any model whose name starts with `GW` is
accepted, so a GoodWe of another family (DT, ES) at the address reads wrong numbers: don't point it at one.

## Before you start

- **A dongle that speaks Modbus TCP**: the WiFi/LAN Kit-20 (over WiFi or its cable) or the LAN Kit. GoodWe's older
  WiFi-only dongles answer only on UDP port 8899, which this plugin doesn't speak. Port 502, unit id 247.
- **Nothing else reading the inverter** over Modbus while the plugin runs (Home Assistant, evcc): the dongle takes few
  clients. SEMS, GoodWe's own app, is fine: it goes through GoodWe's cloud.
- A **fixed address** in your router.
- **Gleanvolt 1.5** or later, which reads its inverter only through a plugin.

## Run it

### Docker (Linux, a Raspberry Pi, a NAS)

```sh
docker run -d --name gleanvolt-plugin-goodwe-inverter --restart unless-stopped --network host \
  -v gleanvolt-plugin-goodwe-inverter:/data \
  -e Gleanvolt__Endpoint=http://localhost:8090 \
  ghcr.io/mpospisil/gleanvolt-plugin-goodwe-inverter:latest
```

`--network host` lets the plugin reach the inverter on your LAN and puts its page on port 8109. Run it on the same
machine as Gleanvolt, or set `Gleanvolt__Endpoint` to Gleanvolt's address and `Gleanvolt__PageUrl` to the page's
address as your browser reaches it (`http://<this machine>:8109/`).

### From the source

```sh
dotnet run --project src/Gleanvolt.Plugin.GoodweInverter -- --Gleanvolt:Endpoint=http://localhost:8090
```

## Set it up

1. Start the plugin, then accept it in Gleanvolt: **Settings → Plugins** lists it as asking to be paired. Press
   **Accept**.
2. On the page, **Find the inverter**, or type its address and **Save and check**. The unit id is 247 unless you
   changed it.

## What it reads

| Gleanvolt's | From | Sign |
|---|---|---|
| Solar | PV1–PV4 power (35105…), summed | |
| Grid | The smart meter's total active power (36025) | Negated: the meter counts export as positive |
| Battery | Battery power (35182) | Negated: the inverter counts discharging as positive |
| State of charge | 37007 | |
| Output per phase | The inverter's L1–L3 power (35125, 35130, 35135) | |

## What it does to the inverter

**The battery hold** sets the EMS mode to "Charge PV" (2) with its power at 0, so the battery charges from the sun
only and never discharges, as evcc holds a GoodWe battery; to release it, the mode and power that were there are
written back. Both are lasting settings: if nothing wrote them back, the battery would stay blocked. So:

- The original mode and power are kept in the plugin's data directory **before** the hold is written. If they can't
  be kept, nothing is written.
- They are written back on release, when the plugin stops, and after **2 minutes without word from Gleanvolt**.
- After a crash, Gleanvolt's first command puts it right: a release writes the original back, a hold carries on. If
  Gleanvolt doesn't come, the same 2 minutes do.
- The hold itself is never kept as the original. An inverter already in "Charge PV" at 0 with nothing kept is somebody
  else's setting, left alone.
- A hold is not armed again within a minute of the last write; a release never waits.

**Export control** writes the export limit (47510) as 0 and switches it on (47509) to stop export, and puts both back
as they were to let it go: when Gleanvolt switches export on, and when you untick **Enable export control**.

- The limit and its switch are kept in the plugin's data directory **before** 0 is written, so a restarted plugin
  still knows the zero is its own and hands it back. If they can't be kept, 0 isn't written.
- With the switch off, your inverter has no export limit: the plugin then reports none, and Gleanvolt doesn't take
  the unused value as your maximum. With it on, Gleanvolt takes your limit as its **Maximum export power**.
- A zero you set yourself is yours: the plugin doesn't keep it as an original, and only raises it when Gleanvolt asks
  for export and knows a maximum.
- Saving a **Maximum export power** in Gleanvolt sets a limit that is switched on to it; a limit that is switched off
  stays off.
- Switching off again is spaced (a minute by default); switching on never waits. Going quiet leaves export as it is.

A command in dry run writes nothing. A hold a live command left on the inverter is still written back when dry run is
switched on: that only undoes Gleanvolt's own change. Reading and searching write nothing.

## Settings

Under the `GoodweInverter` section (`GoodweInverter__Host` as an environment variable), or saved on the page:

| Setting | Default | |
|---|---|---|
| `Host` | | The dongle's `address:port`. The page saves it. |
| `UnitId` | 247 | The inverter's Modbus unit id. The page saves it. |
| `ExportOffSpacing` | 60 | Seconds between switching export off and switching it off again. Read at start. |
