// Rigol DP832 Control - AutomationModels.cs
// Data for presets, sequences and ramps.
// Copyright (C) 2026 T. Carter
// Free software: GNU General Public License v3 or later (GPL-3.0-or-later). See LICENSE.

namespace Rigol_DP832_Control.Services
{
    /// <summary>One step of a sequence: hold this voltage and current limit for this many seconds.</summary>
    public class SequenceStep
    {
        public double Volts { get; set; }
        public double Amps { get; set; } = 0.1;
        public double Seconds { get; set; } = 1.0;
    }

    /// <summary>One measured point from a ramp.</summary>
    public class RampPoint
    {
        public int Index { get; set; }
        public double Set { get; set; }
        public double Volts { get; set; }
        public double Amps { get; set; }
        public double Watts { get; set; }
        public string Mode { get; set; } = "";
    }

    /// <summary>Saved settings for one channel inside a preset.</summary>
    public class PresetChannel
    {
        public double Volts { get; set; }
        public double Amps { get; set; }
        public double OvpLevel { get; set; }
        public bool OvpOn { get; set; }
        public double OcpLevel { get; set; }
        public bool OcpOn { get; set; }
        public bool OutputOn { get; set; }
    }

    /// <summary>A named set of settings for all three channels.</summary>
    public class Preset
    {
        public string Name { get; set; } = "";
        public PresetChannel[] Channels { get; set; } = { new(), new(), new() };
        public override string ToString() => Name;
    }

    /// <summary>Result saved after a recovery charge, for the 24-hour hold test.</summary>
    public class HoldTestRecord
    {
        public int Channel { get; set; }
        public int Cells { get; set; }
        public double Volts { get; set; }
        public System.DateTime Time { get; set; }
    }
}
