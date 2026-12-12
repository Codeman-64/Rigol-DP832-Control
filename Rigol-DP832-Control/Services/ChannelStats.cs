// Rigol DP832 Control - ChannelStats.cs
// Running min / average / max and energy totals for one channel.
// Copyright (C) 2026 T. Carter
// Free software: GNU General Public License v3 or later (GPL-3.0-or-later). See LICENSE.

using System;
using Rigol_DP832_Control.Instrument;

namespace Rigol_DP832_Control.Services
{
    public sealed class ChannelStats
    {
        public long Count { get; private set; }
        public double MinV { get; private set; }
        public double MaxV { get; private set; }
        public double MinA { get; private set; }
        public double MaxA { get; private set; }
        public double MinW { get; private set; }
        public double MaxW { get; private set; }
        public double AvgV => Count == 0 ? 0 : _sumV / Count;
        public double AvgA => Count == 0 ? 0 : _sumA / Count;
        public double AvgW => Count == 0 ? 0 : _sumW / Count;

        /// <summary>Energy delivered while the output was on, in watt-hours.</summary>
        public double WattHours { get; private set; }

        /// <summary>Charge delivered while the output was on, in amp-hours.</summary>
        public double AmpHours { get; private set; }

        private double _sumV, _sumA, _sumW;
        private DateTime? _last;

        public ChannelStats() => Reset();

        /// <summary>Adds one reading. Only readings with the output on are counted.</summary>
        public void Add(ChannelReading r, DateTime time)
        {
            if (r.OutputOn)
            {
                if (Count == 0)
                {
                    MinV = MaxV = r.Volts;
                    MinA = MaxA = r.Amps;
                    MinW = MaxW = r.Watts;
                }
                MinV = Math.Min(MinV, r.Volts); MaxV = Math.Max(MaxV, r.Volts);
                MinA = Math.Min(MinA, r.Amps);  MaxA = Math.Max(MaxA, r.Amps);
                MinW = Math.Min(MinW, r.Watts); MaxW = Math.Max(MaxW, r.Watts);
                _sumV += r.Volts; _sumA += r.Amps; _sumW += r.Watts;
                Count++;

                if (_last.HasValue)
                {
                    double hours = (time - _last.Value).TotalHours;
                    if (hours > 0 && hours < 10.0 / 3600)   // skip gaps over 10 s (e.g. link trouble)
                    {
                        WattHours += r.Watts * hours;
                        AmpHours += r.Amps * hours;
                    }
                }
            }
            _last = time;
        }

        public void Reset()
        {
            Count = 0;
            MinV = MaxV = MinA = MaxA = MinW = MaxW = 0;
            _sumV = _sumA = _sumW = 0;
            WattHours = AmpHours = 0;
            _last = null;
        }
    }
}
