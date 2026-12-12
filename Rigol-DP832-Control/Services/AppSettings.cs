// Rigol DP832 Control - AppSettings.cs
// Settings saved between runs, as JSON in %AppData%\Rigol-DP832-Control.
// Copyright (C) 2026 T. Carter
// Free software: GNU General Public License v3 or later (GPL-3.0-or-later). See LICENSE.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Rigol_DP832_Control.Services
{
    public sealed class AppSettings
    {
        public string LastResource { get; set; } = "";
        public bool OutputsOffOnConnect { get; set; } = true;

        /// <summary>Minimum gap between commands, in ms. Raise it if commands start getting lost.</summary>
        public int CommandGapMs { get; set; } = 25;

        /// <summary>Software limits per channel (CH1, CH2, CH3). The app refuses settings above these.</summary>
        public double[] MaxVoltage { get; set; } = { 32.0, 32.0, 5.3 };
        public double[] MaxCurrent { get; set; } = { 3.2, 3.2, 3.2 };

        public string LogFolder { get; set; } = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Rigol-DP832-Logs");

        /// <summary>Seconds between CSV rows. 0 = every reading.</summary>
        public double LogIntervalSeconds { get; set; } = 1.0;

        /// <summary>Named presets saved in the app.</summary>
        public List<Preset> Presets { get; set; } = new();

        /// <summary>The sequence last shown in the Sequencer tab.</summary>
        public List<SequenceStep> LastSequence { get; set; } = new();

        /// <summary>Channel colours (CH1, CH2, CH3) as names or #RRGGBB. Used for panels and graph lines.</summary>
        public string[] ChannelColors { get; set; } = DefaultChannelColors.ToArray();
        public static readonly string[] DefaultChannelColors = { "#3CFF73", "#FFC940", "#4FC3F7" };

        /// <summary>The defaults before the device-style panels (blue / orange / green).</summary>
        private static readonly string[] OldDefaultColors = { "#1F77B4", "#FF7F0E", "#2CA02C" };

        /// <summary>Window size and position from last time (null = first run).</summary>
        public double? WindowLeft { get; set; }
        public double? WindowTop { get; set; }
        public double? WindowWidth { get; set; }
        public double? WindowHeight { get; set; }
        public bool WindowMaximized { get; set; }
        public int LastTab { get; set; }

        /// <summary>Show a warning on the supply's own screen while charging.</summary>
        public bool ShowChargeMessage { get; set; } = true;

        /// <summary>Last recovery charge, kept for the 24-hour hold test.</summary>
        public HoldTestRecord? LastRecovery { get; set; }

        // ---------- Load / save ----------

        public static readonly string Folder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Rigol-DP832-Control");
        private static readonly string FilePath = Path.Combine(Folder, "settings.json");
        private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

        public static AppSettings Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath));
                    if (s != null)
                    {
                        if (s.MaxVoltage.Length != 3) s.MaxVoltage = new[] { 32.0, 32.0, 5.3 };
                        if (s.MaxCurrent.Length != 3) s.MaxCurrent = new[] { 3.2, 3.2, 3.2 };
                        if (s.ChannelColors == null || s.ChannelColors.Length != 3) s.ChannelColors = DefaultChannelColors.ToArray();
                        // Untouched old defaults were chosen for a white background: switch to the screen colours.
                        if (s.ChannelColors.SequenceEqual(OldDefaultColors)) s.ChannelColors = DefaultChannelColors.ToArray();
                        return s;
                    }
                }
            }
            catch { /* damaged file: fall back to defaults */ }
            return new AppSettings();
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Folder);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(this, JsonOptions));
            }
            catch { /* not critical */ }
        }
    }
}
