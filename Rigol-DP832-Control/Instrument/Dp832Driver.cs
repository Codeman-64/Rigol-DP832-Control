// Rigol DP832 Control - Dp832Driver.cs
// Typed commands for the DP832 / DP832A, built on ScpiSession.
// Copyright (C) 2026 T. Carter
// Free software: GNU General Public License v3 or later (GPL-3.0-or-later). See LICENSE.

using System;
using System.Globalization;
using System.Threading.Tasks;

namespace Rigol_DP832_Control.Instrument
{
    /// <summary>Fixed facts about one output channel.</summary>
    public record ChannelSpec(int Number, string Name, string Rating,
                              double MaxVoltage, double MaxCurrent,
                              double OvpMax, double OcpMax);

    /// <summary>One set of live readings from a channel.</summary>
    public record ChannelReading(double Volts, double Amps, double Watts, bool OutputOn, string Mode);

    /// <summary>OVP / OCP levels and whether each is enabled.</summary>
    public record ProtectionState(double OvpLevel, bool OvpOn, double OcpLevel, bool OcpOn);

    public sealed class Dp832Driver
    {
        /// <summary>Settable ranges from the DP800 Programming Guide (same for DP832 and DP832A).</summary>
        public static readonly ChannelSpec[] Specs =
        {
            new(1, "CH1", "30 V / 3 A", 32.0, 3.2, 33.0, 3.3),
            new(2, "CH2", "30 V / 3 A", 32.0, 3.2, 33.0, 3.3),
            new(3, "CH3", "5 V / 3 A",   5.3, 3.2,  5.5, 3.3),
        };

        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        private readonly ScpiSession _s;

        public Dp832Info Info { get; }

        public Dp832Driver(ScpiSession session, Dp832Info info)
        {
            _s = session;
            Info = info;
        }

        /// <summary>Smallest voltage step, in volts.</summary>
        public double VoltageStep => Info.VoltageStep;

        /// <summary>Smallest current step, in amps (0.1 mA with the accuracy option, 1 mA without).</summary>
        public double CurrentStep => Info.HighResolution ? 0.0001 : 0.001;

        public string VoltageFormat => Info.HighResolution ? "0.000" : "0.00";
        public string CurrentFormat => Info.HighResolution ? "0.0000" : "0.000";

        // ---------- Settings ----------

        public Task SetVoltageAsync(int ch, double volts) =>
            _s.WriteAsync($":SOURce{ch}:VOLTage {volts.ToString(VoltageFormat, Inv)}");

        public Task SetCurrentAsync(int ch, double amps) =>
            _s.WriteAsync($":SOURce{ch}:CURRent {amps.ToString(CurrentFormat, Inv)}");

        public async Task<(double Volts, double Amps)> GetSetpointsAsync(int ch)
        {
            double v = Parse(await _s.QueryAsync($":SOURce{ch}:VOLTage?"));
            double a = Parse(await _s.QueryAsync($":SOURce{ch}:CURRent?"));
            return (v, a);
        }

        // ---------- Outputs ----------

        public Task SetOutputAsync(int ch, bool on) =>
            _s.WriteAsync($":OUTPut CH{ch},{(on ? "ON" : "OFF")}");

        public async Task SetAllOutputsAsync(bool on)
        {
            foreach (var spec in Specs)
                await SetOutputAsync(spec.Number, on);
        }

        // ---------- Protection (OVP / OCP) ----------

        public async Task<ProtectionState> GetProtectionAsync(int ch)
        {
            double ovp = Parse(await _s.QueryAsync($":OUTPut:OVP:VALue? CH{ch}"));
            bool ovpOn = IsTrue(await _s.QueryAsync($":OUTPut:OVP? CH{ch}"));
            double ocp = Parse(await _s.QueryAsync($":OUTPut:OCP:VALue? CH{ch}"));
            bool ocpOn = IsTrue(await _s.QueryAsync($":OUTPut:OCP? CH{ch}"));
            return new ProtectionState(ovp, ovpOn, ocp, ocpOn);
        }

        public Task SetOvpLevelAsync(int ch, double volts) =>
            _s.WriteAsync($":OUTPut:OVP:VALue CH{ch},{volts.ToString(VoltageFormat, Inv)}");

        public Task SetOcpLevelAsync(int ch, double amps) =>
            _s.WriteAsync($":OUTPut:OCP:VALue CH{ch},{amps.ToString(CurrentFormat, Inv)}");

        public Task SetOvpEnabledAsync(int ch, bool on) =>
            _s.WriteAsync($":OUTPut:OVP CH{ch},{(on ? "ON" : "OFF")}");

        public Task SetOcpEnabledAsync(int ch, bool on) =>
            _s.WriteAsync($":OUTPut:OCP CH{ch},{(on ? "ON" : "OFF")}");

        /// <summary>Has OVP or OCP tripped on this channel?</summary>
        public async Task<(bool Ovp, bool Ocp)> GetTripsAsync(int ch)
        {
            bool ovp = IsTrue(await _s.QueryAsync($":OUTPut:OVP:QUES? CH{ch}"));
            bool ocp = IsTrue(await _s.QueryAsync($":OUTPut:OCP:QUES? CH{ch}"));
            return (ovp, ocp);
        }

        public async Task ClearTripsAsync(int ch)
        {
            await _s.WriteAsync($":OUTPut:OVP:CLEAR CH{ch}");
            await _s.WriteAsync($":OUTPut:OCP:CLEAR CH{ch}");
        }

        // ---------- Tracking and supply memory ----------

        /// <summary>CH1/CH2 tracking: CH2 follows CH1's voltage setting.</summary>
        public Task SetTrackingAsync(bool on) =>
            _s.WriteAsync($":OUTPut:TRACk CH1,{(on ? "ON" : "OFF")}");

        public async Task<bool> GetTrackingAsync() =>
            IsTrue(await _s.QueryAsync(":OUTPut:TRACk? CH1"));

        /// <summary>Saves the supply's current settings into its own memory slot (1-10).</summary>
        public Task SaveToMemoryAsync(int slot) => _s.WriteAsync($"*SAV {slot}");

        /// <summary>Recalls settings from the supply's memory slot (1-10).</summary>
        public Task RecallFromMemoryAsync(int slot) => _s.WriteAsync($"*RCL {slot}");

        // ---------- The supply's own screen ----------

        /// <summary>Display mode: NORMal, WAVE, DIAL or CLAS (classic).</summary>
        public Task SetDisplayModeAsync(string mode) => _s.WriteAsync($":DISPlay:MODE {mode}");

        /// <summary>Selects the channel highlighted on the supply (the one the Waveform view shows).</summary>
        public Task SelectChannelAsync(int ch) => _s.WriteAsync($":INSTrument:NSELect {ch}");

        /// <summary>Screen on/off. Off only works in remote mode; returning to local turns it back on.</summary>
        public Task SetScreenAsync(bool on) => _s.WriteAsync($":DISPlay {(on ? "ON" : "OFF")}");

        /// <summary>Maximum characters the supply accepts for screen text.</summary>
        public const int MaxScreenText = 45;

        /// <summary>
        /// Shows text on the supply's screen (max 45 characters). X 0-320 and Y 0-240 set the
        /// upper-left corner; leave both null for the supply's default position (5,110).
        /// </summary>
        public Task ShowTextAsync(string text, int? x = null, int? y = null)
        {
            string clean = text.Replace("\"", "'");
            if (clean.Length > MaxScreenText) clean = clean[..MaxScreenText];
            string pos = x.HasValue ? (y.HasValue ? $",{x},{y}" : $",{x}") : "";
            return _s.WriteAsync($":DISPlay:TEXT \"{clean}\"{pos}");
        }

        public Task ClearTextAsync() => _s.WriteAsync(":DISPlay:TEXT:CLEar");

        // ---------- Readings ----------

        /// <summary>Reads V, I, P, output state and regulation mode (CV / CC / UR) for one channel.</summary>
        public async Task<ChannelReading> ReadChannelAsync(int ch)
        {
            string[] p = (await _s.QueryAsync($":MEASure:ALL? CH{ch}")).Split(',');
            if (p.Length < 3) throw new FormatException($"Unexpected reply to :MEASure:ALL? CH{ch}");

            bool on = IsTrue(await _s.QueryAsync($":OUTPut? CH{ch}"));

            string mode = on
                ? (await _s.QueryAsync($":OUTPut:MODE? CH{ch}")).Trim().ToUpperInvariant()
                : "OFF";

            return new ChannelReading(Parse(p[0]), Parse(p[1]), Parse(p[2]), on, mode);
        }

        // ---------- Helpers ----------

        /// <summary>Rounds a value to the nearest step the supply accepts.</summary>
        public static double Snap(double value, double step) => Math.Round(value / step) * step;

        private static double Parse(string s) => double.Parse(s.Trim(), NumberStyles.Float, Inv);

        private static bool IsTrue(string reply)
        {
            string r = reply.Trim().ToUpperInvariant();
            return r == "ON" || r == "1" || r == "YES";
        }
    }
}
