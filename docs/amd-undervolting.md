# AMD Ryzen Undervolting (Curve Optimizer)

G-Helper supports AMD Ryzen Curve Optimizer (CO) undervolting via the
[ryzen_smu](https://github.com/amkillam/ryzen_smu) kernel driver.

The feature is **hidden** unless the driver is loaded and the CPU is supported.
CO values **reset on every reboot** for safety.

---

## Requirements

- AMD Ryzen CPU (see supported list below)
- [ryzen_smu](https://github.com/amkillam/ryzen_smu) kernel module loaded
- G-Helper udev rules installed (provides write access to `/sys/kernel/ryzen_smu_drv/`)

## Supported CPUs

| Codename | Generation | Status |
|----------|-----------|--------|
| Raphael / Dragon Range | Zen 4 (Ryzen 7000 desktop / 7045HX mobile) | Tested |
| Phoenix | Zen 4 APU (Ryzen 7040) | Enabled (MP1, not validated) |
| Hawk Point | Zen 4 refresh (Ryzen 8000 mobile) | Enabled (MP1, not validated) |
| Vermeer | Zen 3 (Ryzen 5000 desktop) | Enabled (validated at startup) |
| Cezanne | Zen 3 APU (Ryzen 5000G) | Enabled (MP1, not validated) |
| Rembrandt | Zen 3+ APU (Ryzen 6000 mobile) | Enabled (MP1, not validated) |
| Granite Ridge | Zen 5 (Ryzen 9000 desktop) | Enabled (validated at startup) |
| Strix Point | Zen 5 mobile (Ryzen AI 300) | Enabled (MP1, not validated) |
| Strix Halo | Zen 5 (Ryzen AI 300 HX) | Enabled (MP1, not validated) |

Vermeer, Raphael and Granite Ridge get a read-only test command at startup. If it fails, CO disables
itself before any writes happen. The driver can report success for a command that the SMU rejected,
so this does not prove that the SMU knows the command.
APUs (Cezanne, Rembrandt, Phoenix, Hawk Point, Strix Point, Strix Halo)
use the MP1 mailbox like Windows G-Helper and ryzenadj. MP1 has no read command,
so these have no probe and no read-back.

## How it works

Curve Optimizer adjusts the voltage-frequency curve per core. Negative offsets
lower voltage at each frequency point, reducing power and heat while maintaining
the same clock speeds. This allows the CPU to boost higher within the same
thermal/power budget.

G-Helper sends SMU mailbox commands via the driver's sysfs interface:
- `smu_args` - 24 bytes (6x uint32 LE) command arguments
- `rsmu_cmd`, or `mp1_smu_cmd` on APUs - 4 bytes, triggers the command and
  blocks until SMU responds

## Per core

"Per core (advanced)" in Fans + Power sets one offset for each core of the current mode. It needs the
read command, so APUs do not have it. All cores start at the all-core offset. Once a core has another
offset, the offsets are kept, also while per core is turned off; Reset clears them. A change is only
saved. Apply writes the offsets. With auto-apply on, G-Helper also writes them when it starts, when it
changes the mode and after sleep.
Tested on one CPU so far, a Ryzen 9 7845HX: one core at another offset than the rest, with Apply and
after a mode change.

- AMD turns off cores in many models, and the SMU counts those slots too. Which ones differs
  from chip to chip. G-Helper asks the SMU which slots are active and compares the number of
  cores per CCD with Linux. If they differ, per core is not available and the log shows both.
- The window shows the slots in the order of the SMU. That is not always the place on the chip.
- While a CPU is offline in Linux (also with SMT turned off there), per core is not available until
  G-Helper has found the cores once.
- "CPU 8" is the core of Linux CPU 8, counted from 0. The log line
  `RyzenSmu: cores (CPU=slot)` shows the slot of each core.
- G-Helper reads back each core. If one did not take its offset, it tries a second time. If that does
  not help, it stops, sets all cores to 0 and shows which core it was, in Fans + Power and as a
  notification (unless those are off). If the reset to 0 fails too, the message says so, and only a
  reboot is sure to clear the offsets.
- Other tools give -30 as the lowest offset of Ryzen 5000. The range goes to -40 there too: with
  per core on, the check above catches a CPU that refuses or caps the offset. It cannot tell if an
  offset is stable.
- Config, per mode: `"cpu_uv_per_core_0": 1` and `"cpu_uv_cores_0": "0:-27,1:-30,..."`
  (slot:offset, every active slot). Without the list, all cores are at `cpu_uv_0`.
  With a list that does not fit the CPU, all cores are at 0.

Change one core at a time, and test light and single-core loads too, not only a full load.

## Safety

- **Validation on startup** (RSMU only): sends a read-only `GetDldoPsmMargin` probe before
  allowing any writes. If it fails, CO is disabled entirely.
- **Range clamped**: values limited to [-40, 0] (matches Windows G-Helper)
- **Range config**: `min_uv` / `max_uv` in `~/.config/ghelper/config.json`, for example `"max_uv": 10` allows +10
- **Read-back verification** (RSMU only): per core, every write is verified by reading the value back.
  For all cores at once, core 0 is read back and a difference is logged. Once G-Helper has found the
  cores for per core, each core is verified there too.
- **Non-persistent**: resets on reboot. If unstable values cause a crash,
  a simple reboot restores stock settings.
- **Auto-apply**: optional checkbox to re-apply CO when switching performance
  modes (Silent/Balanced/Turbo). Disabled by default.
