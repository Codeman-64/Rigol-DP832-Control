// Rigol DP832 Control - Dp832Info.cs
// Model, serial, firmware and installed options, read from *IDN? and *OPT?.
// Copyright (C) 2026 T. Carter
// Free software: GNU General Public License v3 or later (GPL-3.0-or-later). See LICENSE.

using System;
using System.Collections.Generic;
using System.Linq;

namespace Rigol_DP832_Control.Instrument
{
    public sealed class Dp832Info
    {
        public string Manufacturer { get; init; } = "";
        public string Model { get; init; } = "";
        public string Serial { get; init; } = "";
        public string Firmware { get; init; } = "";
        public List<string> Options { get; init; } = new();

        /// <summary>True for a DP832A, or a DP832 with the DP8-ACCURACY option (1 mV / 0.1 mA steps).</summary>
        public bool HighResolution =>
            Model.EndsWith("A", StringComparison.OrdinalIgnoreCase) ||
            Options.Contains("DP8-ACCURACY", StringComparer.OrdinalIgnoreCase);

        /// <summary>Smallest voltage step the supply accepts, in volts.</summary>
        public double VoltageStep => HighResolution ? 0.001 : 0.01;

        /// <summary>Smallest OVP setting, in volts.</summary>
        public double OvpMinimum => HighResolution ? 0.001 : 0.01;

        public bool IsDp832Family => Model.StartsWith("DP832", StringComparison.OrdinalIgnoreCase);

        public string ResolutionText => HighResolution
            ? "1 mV steps (DP832A level)"
            : "10 mV steps (standard DP832)";

        /// <summary>Builds the info from the raw *IDN? and *OPT? replies.</summary>
        public static Dp832Info Parse(string idn, string opt)
        {
            string[] p = idn.Split(',');
            var options = opt.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                             .Where(o => o != "0")
                             .ToList();
            return new Dp832Info
            {
                Manufacturer = p.Length > 0 ? p[0].Trim() : "",
                Model = p.Length > 1 ? p[1].Trim() : "",
                Serial = p.Length > 2 ? p[2].Trim() : "",
                Firmware = p.Length > 3 ? p[3].Trim() : "",
                Options = options
            };
        }
    }
}
