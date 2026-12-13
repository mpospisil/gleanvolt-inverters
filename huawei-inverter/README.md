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

Not supported: the larger SUN2000 models (M2 and up), the SmartLogger, the FusionSolar cloud API and direct RS485.
The inverter reports no output per phase, so Gleanvolt's unmetered-phase correction isn't available.

## Before you start

You need:

- A **LUNA2000 battery**. Several towers report as one battery.
- A **Huawei smart meter at the grid connection**: DTSU666-H (three-phase) or DDSU666-H (single-phase), wired to the
  inverter. Behind an EMMA, the EMMA's built-in sensor does this. Without a meter there is no grid figure, and every
  surplus Gleanvolt computes is wrong.
- The inverter's **SDongle** (SDongleA-05) on your network, or an **EMMA** energy manager.
- The **installer account** for the FusionSolar app. Ask your installer if you don't have it.
- A **fixed address** for the SDongle or the EMMA in your router.
- **Gleanvolt 1.5** or later, which reads its inverter only through a plugin.

### Turn on Modbus TCP

It is off from the factory. Until it is on, the port answers but refuses Modbus, and the plugin's search finds the
port but gets no reply.

- **SDongle:** in the FusionSolar app, open **Device commissioning** for the inverter and sign in as the installer.
  Under **Settings → Communication configuration → Dongle parameter settings → Modbus TCP**, choose
  **Enable (Unrestricted)**. The restricted setting answers only the addresses on its list.
- **EMMA:** open the EMMA's commissioning page as the installer, and turn it on under **Commission device →
  Communication settings → Modbus TCP**.

The **unit id** is 1 through the SDongle; behind an EMMA, the one the EMMA gave the inverter (usually 1).

### Only one program at a time

The SDongle serves very few Modbus clients, and the EMMA exactly one. The plugin keeps its connection open, so:

- **Home Assistant's `huawei_solar` integration competes for the same connection.** Run one or the other, or put a
  Modbus proxy in front and point both at it.
- The SDongle now and then sends another client's reply to the plugin. The plugin ignores it and asks again, which
  slows the poll.
- Stop the plugin while something else searches the network, or that search finds the port taken.

### Behind an EMMA

Set `HuaweiInverter__Topology` to `emma` (`PV_INVERTER_TOPOLOGY=emma` with Gleanvolt's deploy scripts). If you turn on Gleanvolt's battery hold, switch off the EMMA's **AI energy
optimisation** and set it to **maximum self-consumption**: only one system may schedule the battery. With the hold
off, Gleanvolt only reads, and the EMMA's settings don't matter.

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

If the plugin is removed for good while a hold is on, set the maximum discharging power back in the FusionSolar app.

Reading and searching write nothing.

## Settings

Under the `HuaweiInverter` section (`HuaweiInverter__Host` as an environment variable), or saved on the page:

| Setting | Default | |
|---|---|---|
| `Host` | | The SDongle's or the EMMA's `address:port`. The page saves it. |
| `UnitId` | 1 | The inverter's Modbus unit id. The page saves it. |
| `Topology` | `dongle` | `dongle`, or `emma` behind an EMMA. Read at start; anything else stops the plugin. |

## Help make it verified

Nobody on the project has a Huawei yet. On the plugin's page, under **Settings → Inverter**, take a **register
snapshot** twice: at night with the battery idle and the house importing, and with the battery charging. Attach both to
[Gleanvolt issue #325](https://github.com/mpospisil/gleanvolt/issues/325), and say whether the grid and battery figures
match the FusionSolar app, sign included. The snapshot leaves out the serial number.
