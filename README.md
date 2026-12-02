# Rigol DP832 Control

Windows software for the **Rigol DP832 / DP832A** triple-output bench power supply.
It controls the supply over **USB or LAN** and shows each channel the way the supply's own screen does.

![Main window](docs/screenshots/main-window.png)

> **Status: v0.9.2 pre-release.** Everything except the battery charger has been tested on a real DP832
> (firmware 00.01.14, with the DP8-ACCURACY option). The charger has not yet been tested with a real battery.

## Features

- **Channel panels.** Each channel is shown like the supply's own display, with live voltage, current, power and CV/CC mode. Each channel's colour can be changed.
- **Full control.** Set voltage and current, outputs on/off, All On / All Off, and a STOP key.
- **Protection.** OVP and OCP levels and on/off, trip banners with Clear, and per-channel app limits that the app will not exceed.
- **CH1/CH2 tracking**, with a TRACK key between the two panels.
- **Graph.** Volts, amps and watts in stacked panes, for any combination of channels. The graph can be paused, and saved as a PNG.
- **Logging and statistics.** CSV logging at a fixed interval. Min, average and max, plus Wh and Ah, while each output is on.
- **Sequencer.** A list of voltage, current and time steps, with repeats. Sequences can be saved and opened.
- **Ramp.** Voltage or current sweeps (up, and optionally back down) with a results table and CSV export.
- **Battery charger.** Li-ion/LiPo, LiHV, LiFePO4, lead-acid, NiMH, and a gentle recovery profile for over-discharged Li-ion cells. It also does a 24-hour hold test. *Not yet tested with a real battery.*
- **Presets.** Named presets saved in the app, plus the supply's own memory slots.
- **Supply screen control.** Display mode, channel select, screen on/off, and text messages on the DP832's own screen. A "do not touch" message is shown while charging.
- **SCPI console** for sending any command.
- **Window size, position, colours and the last-used tab are remembered.**

| Tracking | Graph |
|---|---|
| ![Tracking](docs/screenshots/tracking.png) | ![Graph](docs/screenshots/graph.png) |

| Sequencer | Charger |
|---|---|
| ![Sequencer](docs/screenshots/sequencer.png) | ![Charger](docs/screenshots/charger.png) |

## Requirements

- Windows 10 or 11, 64-bit.
- A **VISA library**, installed separately. Use one of:
  - [NI-VISA](https://www.ni.com/en/support/downloads/drivers/download.ni-visa.html). Tested. Tick ".NET Runtime" when installing.
  - R&S VISA. Smaller, and should also work.
- A Rigol DP832 or DP832A, connected by USB or Ethernet.

The release download is **self-contained**: .NET does not need to be installed.

## Installing

1. Install a VISA library (see above) and restart Windows.
2. Download the ZIP from [Releases](../../releases) and unzip it anywhere.
3. Run `Rigol-DP832-Control.exe`.
4. Click **Scan**, pick the supply, and click **Connect**.

Over LAN, the address looks like `TCPIP0::192.168.x.x::INSTR`. If that fails, try `TCPIP0::192.168.x.x::5555::SOCKET`.

The full **[User Manual (PDF)](docs/Rigol-DP832-Control-User-Manual.pdf)** covers every tab.

## Important safety notes

- **The STOP key and the Esc key are not a safety interlock.** Esc works only while this program's window has the keyboard focus. Never rely on software to protect people or equipment: use the supply's own OVP/OCP and a physical means of disconnection.
- **Battery charging:** stay with it, charge on a non-flammable surface, and fit an inline fuse. The DP832 cannot balance cells, so series lithium packs need their own BMS.
- **This software is provided "as is", without warranty of any kind** (see [LICENSE](LICENSE)). You use it at your own risk.

## Building from source

- Visual Studio 2026 with the **.NET desktop development** workload (.NET 10 SDK).
- Open the solution and press F5. NuGet restores `IviFoundation.Visa` and `ScottPlot.WPF` automatically.
- Self-contained single-file build:

  ```
  dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
  ```

  The output is in `bin\Release\net10.0-windows\win-x64\publish\`.

## Files the program writes

| What | Where |
|---|---|
| Settings | `%AppData%\Rigol-DP832-Control\settings.json` |
| Logs, charge logs | `Documents\Rigol-DP832-Logs` (changeable on the Log & Stats tab) |

## Licence and credits

Rigol DP832 Control is © 2026 T. Carter, released under the [MIT License](LICENSE).
It uses ScottPlot, the DSEG7 font and IVI VISA.NET; see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

This project is not affiliated with or endorsed by RIGOL Technologies. "Rigol" and "DP832" are trademarks of their owner.

Contact: T. Carter, codeman.tcarter@protonmail.com
