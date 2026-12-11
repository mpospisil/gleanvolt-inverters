# GoodWe register dumps

The recordings `GoodweConformanceTests` and `GoodweInverterTests` replay. Each one is a device in a known state:

| File | State | Used for |
|---|---|---|
| `goodwe-night-importing.json` | GW10K-ET, night, battery idle at its floor, importing 850 W; export limit switched off | Grid import is positive; no sun, an idle battery reads about zero |
| `goodwe-battery-charging.json` | GW10K-ET, midday, PV 6600 W, battery charging 3500 W, exporting 1200 W; export limit on at 8000 W | Battery charging is positive, export negative, output per phase |
| `goodwe-night-discharging.json` | GW10K-ET, night, the battery carrying the house at 1200 W | Discharging reads negative |
| `solax-inverter.json` | A SolaX inverter at the address (a copy of the SolaX tests' file) | The probe refuses another family |

**Every GoodWe file is synthetic.** They were generated from evcc's `goodwe-hybrid.yaml` and the `goodwe` library's
`et.py`: the addresses, encodings (32-bit values high word first) and the signs both sources give, with the meter
counting export as positive and the battery counting discharging as positive. Their `note` says so. The signs are
exactly what a real snapshot has to confirm, so the family stays **Expected** until a tester's **Register snapshot →
Download a snapshot**, taken at night while importing and at a sunny midday while the battery charges, replaces the
importing and charging files. The tests' numbers change with them; what they assert doesn't.

The serial number (holding `35003`–`35010`) is left out: the model name at `35011` already says what the device is.
`The_recordings_keep_no_serial_number` fails on a file that keeps any of it.
