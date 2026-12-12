// Rigol DP832 Control - ChargeProfiles.cs
// Battery charge profiles. All values are per cell, and are editable defaults.
// Copyright (C) 2026 T. Carter
// Free software: GNU General Public License v3 or later (GPL-3.0-or-later). See LICENSE.

namespace Rigol_DP832_Control.Services
{
    public enum ChargeMethod
    {
        /// <summary>Constant current, then constant voltage until the current tapers off.</summary>
        CcCv,
        /// <summary>CC/CV absorb, then an optional float (maintenance) voltage.</summary>
        CcCvFloat,
        /// <summary>Constant current for a fixed time (NiMH / NiCd, no temperature sensing).</summary>
        TimedCc,
        /// <summary>Gentle staged charge for a Li-ion cell found at or near 0 V.</summary>
        LiIonRecovery
    }

    /// <param name="Name">Shown in the list.</param>
    /// <param name="ChargeVPerCell">CV target (or voltage ceiling for NiMH), volts per cell.</param>
    /// <param name="FloatVPerCell">Float voltage per cell (lead-acid only).</param>
    /// <param name="TermFraction">End the charge when current falls below this fraction of capacity (C/10 = 0.10).</param>
    /// <param name="MinStartVPerCell">Refuse to start below this voltage per cell.</param>
    /// <param name="MaxStartVPerCell">Refuse to start above this voltage per cell (wrong cell count?).</param>
    /// <param name="DefaultRateC">Default charge current as a fraction of capacity.</param>
    /// <param name="DefaultHours">Safety timeout (or charge time for NiMH).</param>
    public sealed record ChargeProfile(
        string Name, ChargeMethod Method,
        double ChargeVPerCell, double FloatVPerCell, double TermFraction,
        double MinStartVPerCell, double MaxStartVPerCell,
        double DefaultRateC, double DefaultHours, bool IsLithium, string Notes)
    {
        public override string ToString() => Name;
    }

    public static class ChargeProfiles
    {
        public static readonly ChargeProfile[] All =
        {
            new("Li-ion / LiPo (4.20 V per cell)", ChargeMethod.CcCv,
                4.20, 0, 0.10, 2.50, 4.25, 0.5, 4, true,
                "CC then CV at 4.20 V per cell; ends when the current falls to C/10. " +
                "Below 2.5 V per cell, use the recovery profile instead."),

            new("LiHV (4.35 V per cell)", ChargeMethod.CcCv,
                4.35, 0, 0.10, 2.50, 4.40, 0.5, 4, true,
                "Only for cells marked LiHV / 4.35 V. CC then CV; ends at C/10."),

            new("LiFePO4 (3.60 V per cell)", ChargeMethod.CcCv,
                3.60, 0, 0.05, 2.00, 3.65, 0.5, 4, true,
                "CC then CV at 3.60 V per cell; ends when the current falls to C/20."),

            new("Lead-acid SLA / AGM (2.40 V per cell)", ChargeMethod.CcCvFloat,
                2.40, 2.25, 0.02, 1.75, 2.45, 0.2, 12, false,
                "Count cells, not volts: a 12 V battery is 6 cells. Absorb at 2.40 V per cell until the " +
                "current falls to C/50, then float at 2.25 V per cell if ticked (runs until you press Stop)."),

            new("NiMH / NiCd (timed, C/10)", ChargeMethod.TimedCc,
                1.55, 0, 0, 0.50, 1.55, 0.1, 16, false,
                "Constant current for a fixed time (C/10 for about 14-16 h), with a 1.55 V per cell ceiling. " +
                "There is no temperature sensing, so keep the rate low and the time sensible."),

            new("Li-ion recovery (0 V cells)", ChargeMethod.LiIonRecovery,
                4.20, 0, 0.10, 0.00, 4.25, 0.2, 8, true,
                "Wake-up, then pre-charge at C/50 (max 50 mA) to 2.5 V per cell, C/20 to 3.0 V, then a gentle " +
                "0.2C CC/CV charge. Stops if the voltage will not rise. Watch the cell the whole time; " +
                "stop at once if it gets warm or swells. Cells left near 0 V for weeks are better recycled."),
        };
    }
}
