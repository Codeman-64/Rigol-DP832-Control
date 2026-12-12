Pre-release. **Changes since v0.9.2:** the program is now licensed under GPL-3.0-or-later (with an additional permission for VISA libraries; see the README), the manual's screenshots no longer show serial numbers or network addresses, and the program now notes which instrument it has open so the other bench apps skip it during scans.

**Download:** `Rigol-DP832-Control-v0.9.3.zip` below. Unzip it and run `Rigol-DP832-Control.exe`. .NET is included; you only need a VISA library (NI-VISA or R&S VISA) installed first. See the README.

### What it does
- USB and LAN control of the Rigol DP832 / DP832A.
- Channel panels styled like the supply's own screen, with live V / A / W and CV/CC mode. Colours can be changed per channel.
- OVP / OCP, app limits, CH1/CH2 tracking, All On / All Off / STOP.
- Graphs (V, A, W), CSV logging and statistics (min / avg / max, Wh, Ah).
- Sequencer, voltage/current ramp, presets and supply memory.
- Battery charger for Li-ion, LiHV, LiFePO4, lead-acid and NiMH, plus a Li-ion recovery profile.
- Control of the supply's own screen: mode, channel, on/off, text messages.
- SCPI console.

### Tested on
- DP832, firmware 00.01.14, DP8-ACCURACY option, over USB and LAN, Windows 11, NI-VISA.

### Known limitations
- **The battery charger has not yet been tested with a real battery.** Use it attended, with a fuse.
- Classic display mode is refused by older firmware (00.01.14); the app tells you if so.
- The tracking state isn't read when connecting (the query hangs on some firmware), so TRACK always starts off.
- **The STOP / Esc key is not a safety interlock.** Esc works only while the app window has the focus.

### Documentation
The User Manual (PDF) is attached and is also in the `docs` folder of the repository.
