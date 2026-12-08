# Huawei SUN2000 inverter for Gleanvolt

Huawei's SUN2000 hybrid inverters with a LUNA2000 battery, over Modbus TCP, through the inverter's SDongle or an EMMA.
An inverter plugin for [Gleanvolt](https://github.com/mpospisil/gleanvolt): it reads the sun, the grid meter, the
battery and its state of charge for Gleanvolt, and holds the battery when Gleanvolt asks. MIT.

> **Expected, not verified on hardware.** This plugin follows Huawei's documented registers (and evcc's), and nobody
> has run it on a SUN2000 yet. Run Gleanvolt in dry run first. A register snapshot from yours, from the plugin's page,
> is what makes it verified.

## Models

Three-phase SUN2000-KTL-M1 and -MAP0, single-phase -KTL-L1 and -LC0: any model whose name starts with `SUN2000`,
with a Huawei smart meter (DTSU666-H or DDSU666-H) or an EMMA. Export control isn't offered.

## Before you start

- **Modbus TCP on**, in the FusionSolar app: the SDongle's settings (or the EMMA's). Port 502.
- The **unit id**: 1 through the SDongle; behind an EMMA, the one the EMMA assigned to the inverter.
- A **fixed address** in your router.
- **Gleanvolt 1.5** or later, which reads its inverter only through a plugin.

## Run it

### Docker (Linux, a Raspberry Pi, a NAS)

```sh
docker run -d --name gleanvolt-plugin-huawei-inverter --restart unless-stopped --network host \
  -v gleanvolt-plugin-huawei-inverter:/data \
  -e Gleanvolt__Endpoint=http://localhost:8090 \
  ghcr.io/mpospisil/gleanvolt-plugin-huawei-inverter:latest
```

`--network host` lets the plugin reach the inverter on your LAN and puts its page on port 8108. Run it on the same
machine as Gleanvolt, or set `Gleanvolt__Endpoint` to Gleanvolt's address and `Gleanvolt__PageUrl` to the page's
address as your browser reaches it (`http://<this machine>:8108/`).

### From the source

```sh
dotnet run --project src/Gleanvolt.Plugin.HuaweiInverter -- --Gleanvolt:Endpoint=http://localhost:8090
```

## Set it up

1. Start the plugin, then accept it in Gleanvolt: **Settings → Plugins** lists it as asking to be paired. Press
   **Accept**.
2. On the page, choose **SDongle** or **EMMA** (restart the plugin after changing it), then **Find the inverter**, or
   type its address, port and unit id and **Save and check**.

## What it does to the inverter

**The battery hold** writes the inverter's maximum discharging power as 0, and the original back to release it, as
evcc does. It is a lasting setting: if nothing wrote it back, the battery would stay blocked. So:

- The original is kept in the plugin's data directory **before** 0 is written. If it can't be kept, 0 isn't written.
- It is written back on release, when the plugin stops, and after **2 minutes without word from Gleanvolt**.
- After a crash, Gleanvolt's first command puts it right: a release writes the original back, a hold carries on. If
  Gleanvolt doesn't come, the same 2 minutes do.
- 0 is never kept as the original. A register already at 0 with nothing kept is somebody else's setting, left alone.
- A hold is not armed again within a minute of the last write; a release never waits.
- A command in dry run writes nothing. A hold a live command left on the inverter is still written back when dry
  run is switched on: that only undoes Gleanvolt's own change.

Reading and searching write nothing.

## Settings

Under the `HuaweiInverter` section (`HuaweiInverter__Host` as an environment variable), or saved on the page:

| Setting | Default | |
|---|---|---|
| `Host` | | The SDongle's or the EMMA's `address:port`. The page saves it. |
| `UnitId` | 1 | The inverter's Modbus unit id. The page saves it. |
| `Topology` | `dongle` | `dongle`, or `emma` behind an EMMA. Read at start; anything else stops the plugin. |
