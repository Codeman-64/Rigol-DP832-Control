// Rigol DP832 Control - CsvLogger.cs
// Writes readings from all three channels to a CSV file.
// Copyright (C) 2026 T. Carter
// Free software: GNU General Public License v3 or later (GPL-3.0-or-later). See LICENSE.

using System;
using System.Globalization;
using System.IO;
using System.Text;
using Rigol_DP832_Control.Instrument;

namespace Rigol_DP832_Control.Services
{
    public sealed class CsvLogger : IDisposable
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        private StreamWriter? _w;
        private DateTime _start;

        public bool IsRunning => _w != null;
        public string FilePath { get; private set; } = "";
        public long Rows { get; private set; }
        public DateTime LastWrite { get; private set; } = DateTime.MinValue;

        /// <summary>Opens a new file named by date and time in the given folder.</summary>
        public void Start(string folder, string model, string serial)
        {
            Stop();
            Directory.CreateDirectory(folder);
            FilePath = Path.Combine(folder, $"DP832_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
            _w = new StreamWriter(FilePath, false, new UTF8Encoding(false));
            _start = DateTime.Now;
            Rows = 0;

            _w.WriteLine($"# Rigol DP832 Control log, {model} {serial}, started {_start:yyyy-MM-dd HH:mm:ss}");
            var h = new StringBuilder("Timestamp,Elapsed_s");
            for (int ch = 1; ch <= 3; ch++)
                h.Append($",CH{ch}_V,CH{ch}_A,CH{ch}_W,CH{ch}_Output,CH{ch}_Mode");
            _w.WriteLine(h.ToString());
            _w.Flush();
        }

        /// <summary>Writes one row. Readings must hold CH1, CH2, CH3 in order.</summary>
        public void Write(DateTime time, ChannelReading[] readings)
        {
            if (_w == null) return;
            var row = new StringBuilder();
            row.Append(time.ToString("yyyy-MM-dd HH:mm:ss.fff", Inv));
            row.Append(',').Append((time - _start).TotalSeconds.ToString("0.000", Inv));
            foreach (var r in readings)
            {
                row.Append(',').Append(r.Volts.ToString("0.0000", Inv));
                row.Append(',').Append(r.Amps.ToString("0.0000", Inv));
                row.Append(',').Append(r.Watts.ToString("0.0000", Inv));
                row.Append(',').Append(r.OutputOn ? "ON" : "OFF");
                row.Append(',').Append(r.Mode);
            }
            _w.WriteLine(row.ToString());
            _w.Flush();   // keep the file complete even if the PC loses power
            Rows++;
            LastWrite = time;
        }

        public void Stop()
        {
            _w?.Dispose();
            _w = null;
        }

        public void Dispose() => Stop();
    }
}
