# Third-party notices

The Gleanvolt inverter plugins are MIT (see `LICENSE`) and are distributed with, and build on, the components below.
**They are not covered by this repository's licence**: each keeps its own. This file gives the attribution those
licences ask for, in the source tree, in the images and in the release zips alike. Every licence here is permissive.

## Components

| Component | Licence | Copyright |
|---|---|---|
| [Gleanvolt.Inverters.Hosting, Gleanvolt.Devices.Hosting, Gleanvolt.Plugins.Hosting, Gleanvolt.Providers.Contracts, Gleanvolt.Providers.Client, Gleanvolt.Modbus](https://github.com/mpospisil/gleanvolt) | MIT | 2026 Martin Pospisil |
| [NModbus](https://github.com/NModbus/NModbus), through Gleanvolt.Modbus | MIT | 2006 Scott Alexander, 2015 Dmitry Turin |
| ASP.NET Core SignalR client, Microsoft.Extensions.* | MIT | .NET Foundation and Contributors |

## Derived material: the SolaX inverter's register map

Not a dependency (nothing from this project is linked, packaged or shipped), but material was taken from it, so it is
attributed here on the same terms.

| Source | Licence | Copyright |
|---|---|---|
| [wills106/homeassistant-solax-modbus](https://github.com/wills106/homeassistant-solax-modbus) | Apache-2.0 | Copyright 2025 William Swann |

Register addresses, the Power Control block's field order and widths, and several enumerated control values were read
from that integration's `plugin_solax.py` rather than from a SolaX document, because no such document is publicly
available. They travelled here with the driver Gleanvolt had built in, which carried the same attribution:

- `solax-inverter/src/Gleanvolt.Plugin.SolaxInverter/Driver/InverterControlRegister.cs`
- `solax-inverter/src/Gleanvolt.Plugin.SolaxInverter/Driver/InverterPowerControlMode.cs`
- `solax-inverter/src/Gleanvolt.Plugin.SolaxInverter/Driver/InverterPowerControlSetType.cs`
- `solax-inverter/src/Gleanvolt.Plugin.SolaxInverter/Driver/PowerControlPayload.cs`
- `solax-inverter/src/Gleanvolt.Plugin.SolaxInverter/Driver/SolaxModels.cs` (the serial-number prefixes, from `async_determineInverterType`)

Individual register addresses are facts about hardware and not themselves copyrightable, and the implementation here is
independent: different language, different architecture, different control logic. The attribution is given
regardless: assembling and verifying a map like this against real firmware is the substantial work, and the upstream
project's licence costs nothing to honour.

## Derived material: the GoodWe inverter's register map

Not dependencies (nothing from either project is linked, packaged or shipped), but the GoodWe ET's register addresses,
widths, scales and signs were read from them, and the two were checked against each other.

| Source | Licence | Copyright |
|---|---|---|
| [evcc-io/evcc](https://github.com/evcc-io/evcc), `templates/definition/meter/goodwe-hybrid.yaml` | MIT | evcc.io (andig, naltatis, premultiply) |
| [marcelblijleven/goodwe](https://github.com/marcelblijleven/goodwe), `goodwe/et.py` and `goodwe/inverter.py` | MIT | 2021 Marcel Blijleven |

What was taken: the device information block (model and serial at 35011 and 35003), the PV, output-per-phase and
battery power registers, the smart meter's active power, the state of charge, the export limit and its switch
(47510, 47509), and the EMS mode and power (47511, 47512) with evcc's way of holding the battery (mode 2 at 0 W). Used
in `goodwe-inverter/src/Gleanvolt.Plugin.GoodweInverter/Driver/GoodweRegisterMap.cs`; the implementation is independent.
