// Rigol DP832 Control - MainWindow.Charger.cs
// Stage 4b: battery charging (Li-ion, LiHV, LiFePO4, lead-acid, NiMH) and Li-ion recovery.
// Copyright (C) 2026 T. Carter
// Free software: GNU General Public License v3 or later (GPL-3.0-or-later). See LICENSE.

using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Rigol_DP832_Control.Instrument;
using Rigol_DP832_Control.Services;

namespace Rigol_DP832_Control
{
    public partial class MainWindow
    {
        /// <summary>Everything needed for one charge, worked out from the Charger tab.</summary>
        private sealed record ChargePlan(
            int Ch, ChargeProfile P, int Cells, double CapacityAh, double RateC, double Hours, bool Float,
            double VTarget, double FloatV, double ISet, double ITerm, bool CurrentCapped)
        {
            /// <summary>Abort if the battery voltage ever goes above this.</summary>
            public double VMax => Math.Max(VTarget, FloatV) * 1.02 + 0.05;
        }

        // Latest readings from the poll loop (updated in OnSample).
        private ChannelReading[] _latest =
        {
            new(0, 0, 0, false, "OFF"), new(0, 0, 0, false, "OFF"), new(0, 0, 0, false, "OFF")
        };
        private DateTime _latestTime = DateTime.MinValue;

        // Running totals for the charge in progress.
        private double _chgAh, _chgWh;
        private DateTime _chgStart, _chgLastSample, _chgLastCsv;
        private TimeSpan _chgTimeout;
        private string _chgPhase = "";
        private StreamWriter? _chgCsv;

        private ChargeProfile SelectedProfile => ChgProfileBox.SelectedItem as ChargeProfile ?? ChargeProfiles.All[0];

        /// <summary>Called once from Window_Loaded.</summary>
        private void InitCharger()
        {
            foreach (var p in ChargeProfiles.All) ChgProfileBox.Items.Add(p);
            ChgProfileBox.SelectedIndex = 0;
            ApplyProfileDefaults();
            UpdateChargeSummary();
        }

        // =====================================================================
        // Settings on the tab
        // =====================================================================

        private void ChgSelection_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (!IsLoaded) return;
            if (sender == ChgProfileBox) ApplyProfileDefaults();
            UpdateChargeSummary();
        }

        private void ChgText_Changed(object sender, TextChangedEventArgs e)
        {
            if (IsLoaded) UpdateChargeSummary();
        }

        private void ChgFloat_Click(object sender, RoutedEventArgs e) => UpdateChargeSummary();

        private void ApplyProfileDefaults()
        {
            var p = SelectedProfile;
            ChgRateBox.Text = p.DefaultRateC.ToString(CultureInfo.CurrentCulture);
            ChgHoursBox.Text = p.DefaultHours.ToString(CultureInfo.CurrentCulture);
            ChgHoursLabel.Text = p.Method == ChargeMethod.TimedCc ? "Charge time (h)" : "Timeout (h)";
            ChgFloatCheck.Visibility = p.Method == ChargeMethod.CcCvFloat ? Visibility.Visible : Visibility.Collapsed;
            ChgNotesText.Text = p.Notes;
        }

        private bool TryBuildPlan(out ChargePlan? plan, out string error)
        {
            plan = null;
            var p = SelectedProfile;
            int ch = ChgChannelBox.SelectedIndex + 1;
            var panel = Panels[ch - 1];
            double vStep = _drv?.VoltageStep ?? 0.001;
            double iStep = _drv?.CurrentStep ?? 0.001;

            int maxCells = (int)Math.Floor(panel.MaxVoltage / p.ChargeVPerCell + 1e-9);
            if (maxCells < 1)
            {
                error = $"CH{ch} cannot reach {p.ChargeVPerCell} V per cell (limit {panel.MaxVoltage:0.###} V). Use CH1 or CH2.";
                return false;
            }
            if (!int.TryParse(ChgCellsBox.Text.Trim(), out int cells) || cells < 1 || cells > maxCells)
            {
                error = $"Cells must be 1 to {maxCells} on CH{ch} for this battery type.";
                return false;
            }
            if (!ReadBox(ChgCapacityBox, out double mAh) || mAh < 20 || mAh > 500000)
            {
                error = "Capacity must be 20 to 500,000 mAh.";
                return false;
            }
            if (!ReadBox(ChgRateBox, out double rate) || rate < 0.01 || rate > 1.0)
            {
                error = "Rate must be 0.01C to 1C.";
                return false;
            }
            if (!ReadBox(ChgHoursBox, out double hours) || hours < 0.1 || hours > 48)
            {
                error = $"{ChgHoursLabel.Text} must be 0.1 to 48 hours.";
                return false;
            }

            double capAh = mAh / 1000.0;
            double wanted = rate * capAh;
            double iSet = Dp832Driver.Snap(Math.Min(wanted, panel.MaxCurrent), iStep);
            if (iSet < 0.001) iSet = 0.001;
            double iTerm = Math.Max(p.TermFraction * capAh, 0.002);

            plan = new ChargePlan(
                ch, p, cells, capAh, rate, hours,
                p.Method == ChargeMethod.CcCvFloat && ChgFloatCheck.IsChecked == true,
                Dp832Driver.Snap(p.ChargeVPerCell * cells, vStep),
                Dp832Driver.Snap(p.FloatVPerCell * cells, vStep),
                iSet, iTerm, wanted > panel.MaxCurrent + 1e-9);
            error = "";
            return true;
        }

        private void UpdateChargeSummary()
        {
            if (!TryBuildPlan(out var plan, out string error) || plan == null)
            {
                ChgSummaryText.Text = error;
                ChgSummaryText.Foreground = System.Windows.Media.Brushes.Firebrick;
                return;
            }
            ChgSummaryText.Foreground = System.Windows.Media.Brushes.Black;
            ChgSummaryText.Text = DescribePlan(plan);
        }

        private static string DescribePlan(ChargePlan c)
        {
            string capped = c.CurrentCapped ? " (capped at the channel's current limit)" : "";
            return c.P.Method switch
            {
                ChargeMethod.CcCv =>
                    $"{c.Cells}S: charge to {c.VTarget:0.000} V at {c.ISet:0.000} A{capped}; ends when the current falls " +
                    $"below {c.ITerm:0.000} A, or after {c.Hours} h at most.",
                ChargeMethod.CcCvFloat =>
                    $"{c.Cells} cells: absorb at {c.VTarget:0.000} V, {c.ISet:0.000} A{capped}, until the current falls below " +
                    $"{c.ITerm:0.000} A (max {c.Hours} h)" +
                    (c.Float ? $", then float at {c.FloatV:0.000} V until you press Stop." : ", then stop."),
                ChargeMethod.TimedCc =>
                    $"{c.Cells} cells: {c.ISet:0.000} A{capped} for {c.Hours} h, voltage ceiling {c.VTarget:0.000} V.",
                ChargeMethod.LiIonRecovery =>
                    $"{c.Cells}S recovery: wake-up, pre-charge to {2.5 * c.Cells:0.0} V then {3.0 * c.Cells:0.0} V, " +
                    $"then {c.ISet:0.000} A{capped} to {c.VTarget:0.000} V; ends below {c.ITerm:0.000} A (max {c.Hours} h).",
                _ => ""
            };
        }

        /// <summary>Short chemistry name for the supply's screen message (45 characters max in total).</summary>
        private static string ShortChemistry(ChargeProfile p) => p.Method switch
        {
            ChargeMethod.LiIonRecovery => "Li RECOVERY",
            ChargeMethod.TimedCc => "NiMH",
            ChargeMethod.CcCvFloat => "LEAD-ACID",
            _ => p.ChargeVPerCell switch { 3.60 => "LiFePO4", 4.35 => "LiHV", _ => "Li-ion" }
        };

        // =====================================================================
        // Check battery (measure only)
        // =====================================================================

        /// <summary>
        /// Measures the battery by trickling 10 mA with the voltage limited to the ceiling.
        /// In CC the output voltage is (very nearly) the battery voltage. Leaves the output ON.
        /// </summary>
        private async Task<(double Volts, double Amps, bool OpenCircuit)> ProbeAsync(int ch, double ceiling, CancellationToken ct)
        {
            await _drv!.SetOutputAsync(ch, false);
            await _drv.SetCurrentAsync(ch, 0.010);
            await _drv.SetVoltageAsync(ch, ceiling);
            await _drv.SetOutputAsync(ch, true);
            _outputsOn[ch - 1] = true;
            _runOutputOnSince = DateTime.Now;
            await Task.Delay(2500, ct);
            var r = await _drv.ReadChannelAsync(ch);
            bool open = r.Mode == "CV" && r.Amps < 0.002;   // no current flows: nothing there, or already full
            return (r.Volts, r.Amps, open);
        }

        private async void ChgCheck_Click(object sender, RoutedEventArgs e)
        {
            if (_drv == null || IsRunActive) return;
            if (!TryBuildPlan(out var plan, out string error) || plan == null) { Warn(error); return; }
            int ch = plan.Ch;
            var panel = Panels[ch - 1];
            panel.SetLocked(true, "battery check");
            ChgCheckButton.IsEnabled = ChgStartButton.IsEnabled = false;
            try
            {
                ChgPhaseText.Text = "Checking battery...";
                var probe = await ProbeAsync(ch, plan.VTarget, CancellationToken.None);
                await _drv.SetOutputAsync(ch, false);
                double vCell = probe.Volts / plan.Cells;
                string msg;
                if (probe.OpenCircuit)
                    msg = "No current flowed: no battery is connected, or it is already at the charge voltage.";
                else if (vCell < plan.P.MinStartVPerCell)
                    msg = $"{probe.Volts:0.000} V = {vCell:0.000} V per cell: too low for a normal charge." +
                          (plan.P.IsLithium ? "\nUse the Li-ion recovery profile, or recycle the cell." : "");
                else if (vCell > plan.P.MaxStartVPerCell)
                    msg = $"{probe.Volts:0.000} V = {vCell:0.000} V per cell: too high for this battery type. Check the cell count.";
                else
                    msg = $"{probe.Volts:0.000} V = {vCell:0.000} V per cell: OK to charge.";
                ChgVoltsText.Text = $"Battery: {probe.Volts:0.000} V";
                ChgPhaseText.Text = "Idle";
                Log($"Battery check on CH{ch}: {probe.Volts:0.000} V ({vCell:0.000} V per cell).");
                MessageBox.Show(this, msg, "Check battery", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                Log($"! Battery check failed: {ex.Message}");
                try { await _drv!.SetOutputAsync(ch, false); } catch { }
            }
            finally
            {
                try { await panel.RefreshAsync(); } catch { }
                panel.SetLocked(false);
                SetRunUi(IsRunActive);
                ChgPhaseText.Text = "Idle";
            }
        }

        // =====================================================================
        // Charging
        // =====================================================================

        private async void ChgStart_Click(object sender, RoutedEventArgs e)
        {
            if (_drv == null || IsRunActive) return;
            if (!TryBuildPlan(out var plan, out string error) || plan == null) { Warn(error); return; }

            var sb = new StringBuilder();
            sb.AppendLine($"Start charging on CH{plan.Ch}?");
            sb.AppendLine();
            sb.AppendLine($"{plan.P.Name}, {plan.CapacityAh * 1000:0} mAh");
            sb.AppendLine(DescribePlan(plan));
            sb.AppendLine();
            if (plan.P.IsLithium && plan.Cells > 1)
                sb.AppendLine("This pack must have its own BMS: this supply cannot balance the cells.");
            if (plan.P.Method == ChargeMethod.LiIonRecovery)
                sb.AppendLine("Recovery: stay with the cell. Stop at once if it gets warm or swells.");
            sb.AppendLine("Charge attended, on a non-flammable surface, with an inline fuse.");
            if (MessageBox.Show(this, sb.ToString(), "Start charge", MessageBoxButton.OKCancel,
                                MessageBoxImage.Warning) != MessageBoxResult.OK)
                return;

            _runCts = new CancellationTokenSource();
            _stopReason = "";
            _runTask = RunChargeAsync(plan, _runCts.Token);
            await _runTask;
        }

        private async Task RunChargeAsync(ChargePlan plan, CancellationToken ct)
        {
            int ch = plan.Ch;
            var panel = Panels[ch - 1];
            panel.SetLocked(true, "charger");
            SetRunUi(true);

            _chgAh = _chgWh = 0;
            _chgStart = _chgLastSample = DateTime.Now;
            _chgLastCsv = DateTime.MinValue;
            _chgTimeout = TimeSpan.FromHours(plan.P.Method == ChargeMethod.TimedCc ? plan.Hours + 0.1 : plan.Hours);
            ChgLimitText.Text = plan.P.Method == ChargeMethod.TimedCc
                ? $"Stops after: {plan.Hours} h"
                : $"Stops below: {plan.ITerm:0.000} A";

            bool ok = false, floating = false;
            OpenChargeCsv(plan);
            Log($"Charge started on CH{ch}: {plan.P.Name}, {plan.Cells} cell(s), {plan.CapacityAh * 1000:0} mAh. {DescribePlan(plan)}");
            await ShowChargeMessageAsync($"CH{ch} CHARGING {plan.Cells}S {ShortChemistry(plan.P)} - DO NOT TOUCH");

            try
            {
                SetPhase("Checking battery");
                var probe = await ProbeAsync(ch, plan.VTarget, ct);
                double vCell = probe.Volts / plan.Cells;
                Log($"Battery measured {probe.Volts:0.000} V ({vCell:0.000} V per cell).");

                if (plan.P.Method != ChargeMethod.LiIonRecovery)
                {
                    if (probe.OpenCircuit)
                        throw new InvalidOperationException("No battery detected, or it is already full (no current flows at the charge voltage).");
                    if (vCell < plan.P.MinStartVPerCell)
                        throw new InvalidOperationException($"{vCell:0.000} V per cell is too low for a normal charge." +
                            (plan.P.IsLithium ? " Use the Li-ion recovery profile, or recycle the cell." : ""));
                    if (vCell > plan.P.MaxStartVPerCell)
                        throw new InvalidOperationException($"{vCell:0.000} V per cell is too high for this battery type. Check the cell count.");
                }

                switch (plan.P.Method)
                {
                    case ChargeMethod.CcCv:
                        await CcCvAsync(plan, plan.ISet, plan.VTarget, "Charging", ct);
                        break;
                    case ChargeMethod.CcCvFloat:
                        await CcCvAsync(plan, plan.ISet, plan.VTarget, "Absorb", ct);
                        if (plan.Float)
                        {
                            floating = true;
                            await FloatAsync(plan, ct);
                        }
                        break;
                    case ChargeMethod.TimedCc:
                        await TimedAsync(plan, ct);
                        break;
                    case ChargeMethod.LiIonRecovery:
                        await RecoveryAsync(plan, probe.Volts, ct);
                        break;
                }
                ok = true;
            }
            catch (OperationCanceledException)
            {
                if (floating) { ok = true; Log("Float ended."); }
                else Log($"Charge on CH{ch} stopped. {_stopReason}");
            }
            catch (Exception ex)
            {
                Log($"! Charge on CH{ch} aborted: {ex.Message}");
                SetPhase("Aborted: " + ex.Message);
                MessageBox.Show(this, ex.Message, "Charge aborted", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                try { await _drv!.SetOutputAsync(ch, false); } catch { /* may be disconnecting */ }
                Log($"Charge on CH{ch} {(ok ? "complete" : "ended")}: {_chgAh * 1000:0.0} mAh, {_chgWh:0.000} Wh in " +
                    $"{DateTime.Now - _chgStart:hh\\:mm\\:ss}. Output OFF.");
                if (ok) SetPhase("Complete - output off");
                else if (!_chgPhase.StartsWith("Aborted")) SetPhase("Stopped - output off");
                CloseChargeCsv();
                await ClearChargeMessageAsync();
                try { await panel.RefreshAsync(); } catch { }
                panel.SetLocked(false);
                _runCts = null;
                _runTask = null;
                SetRunUi(false);
            }
        }

        /// <summary>CC then CV at vTarget. Returns when the current stays below the end current for 30 s.</summary>
        private async Task CcCvAsync(ChargePlan plan, double iSet, double vTarget, string label, CancellationToken ct)
        {
            int ch = plan.Ch;
            await _drv!.SetVoltageAsync(ch, vTarget);
            await _drv.SetCurrentAsync(ch, iSet);
            await EnsureOutputOnAsync(ch);
            var phaseStart = DateTime.Now;
            int lowCount = 0;

            while (true)
            {
                await Task.Delay(1000, ct);
                var r = Sample(plan, checkTimeout: true);
                SetPhase(r.Mode switch
                {
                    "CC" => $"{label}: constant current",
                    "CV" => $"{label}: constant voltage (topping off)",
                    _    => $"{label}: {r.Mode}"
                });

                if (r.Mode == "CV" && r.Amps < plan.ITerm) lowCount++;
                else lowCount = 0;

                if (lowCount >= 30 && (DateTime.Now - phaseStart).TotalSeconds > 60)
                {
                    Log($"{label} done: current {r.Amps:0.0000} A, below {plan.ITerm:0.000} A for 30 s.");
                    return;
                }
            }
        }

        /// <summary>Lead-acid float: holds the float voltage until Stop is pressed.</summary>
        private async Task FloatAsync(ChargePlan plan, CancellationToken ct)
        {
            await _drv!.SetVoltageAsync(plan.Ch, plan.FloatV);
            Log($"Float at {plan.FloatV:0.000} V started. Press Stop to end it.");
            while (true)
            {
                await Task.Delay(1000, ct);
                Sample(plan, checkTimeout: false);
                SetPhase("Float (maintenance) - press Stop to end");
            }
        }

        /// <summary>NiMH / NiCd: constant current for a fixed time.</summary>
        private async Task TimedAsync(ChargePlan plan, CancellationToken ct)
        {
            int ch = plan.Ch;
            await _drv!.SetVoltageAsync(ch, plan.VTarget);
            await _drv.SetCurrentAsync(ch, plan.ISet);
            await EnsureOutputOnAsync(ch);
            var end = _chgStart.AddHours(plan.Hours);
            while (DateTime.Now < end)
            {
                await Task.Delay(1000, ct);
                Sample(plan, checkTimeout: true);
                SetPhase($"Timed charge: {end - DateTime.Now:hh\\:mm\\:ss} left");
            }
            Log($"Timed charge finished after {plan.Hours} h.");
        }

        /// <summary>Li-ion recovery: wake-up, two pre-charge stages, gentle CC/CV, then the rest voltage for the hold test.</summary>
        private async Task RecoveryAsync(ChargePlan plan, double startVolts, CancellationToken ct)
        {
            int ch = plan.Ch;
            double n = plan.Cells;
            bool skipPreCharge = startVolts / n >= 3.0;

            if (!skipPreCharge)
            {
                // 1: wake-up. A tripped protection board often resets when a small charge current is offered.
                SetPhase("Recovery 1/4: wake-up (30 mA)");
                await _drv!.SetVoltageAsync(ch, plan.VTarget);
                await _drv.SetCurrentAsync(ch, 0.030);
                await EnsureOutputOnAsync(ch);
                var t0 = DateTime.Now;
                ChannelReading r;
                while (true)
                {
                    await Task.Delay(1000, ct);
                    r = Sample(plan, checkTimeout: true);
                    if (r.Volts / n >= 3.0)
                    {
                        Log($"Voltage rose to {r.Volts:0.000} V: protection reset. Skipping pre-charge.");
                        skipPreCharge = true;
                        break;
                    }
                    if ((DateTime.Now - t0).TotalSeconds >= 30) break;
                }
                if (!skipPreCharge && r.Mode == "CV" && r.Amps < 0.002)
                    throw new InvalidOperationException("No current flows: no cell detected, or its protection board will not reset.");
            }

            if (!skipPreCharge)
            {
                // 2 and 3: very low current until the cell voltage comes up.
                double i1 = Math.Max(Math.Min(plan.CapacityAh / 50, 0.050), 0.005);
                await ChargeToVoltageAsync(plan, i1, 2.5 * n, "Recovery 2/4: pre-charge to 2.5 V per cell", TimeSpan.FromMinutes(30), ct);
                double i2 = Math.Max(Math.Min(plan.CapacityAh / 20, plan.ISet), 0.005);
                await ChargeToVoltageAsync(plan, i2, 3.0 * n, "Recovery 3/4: pre-charge to 3.0 V per cell", TimeSpan.FromMinutes(30), ct);
            }

            // 4: gentle CC/CV.
            await CcCvAsync(plan, plan.ISet, plan.VTarget, "Recovery 4/4: gentle charge", ct);

            // Rest, then measure for the hold test.
            SetPhase("Resting 30 s before measuring");
            await _drv!.SetOutputAsync(ch, false);
            _outputsOn[ch - 1] = false;
            await Task.Delay(30000, ct);
            var rest = await ProbeAsync(ch, plan.VTarget, ct);
            await _drv.SetOutputAsync(ch, false);
            _outputsOn[ch - 1] = false;

            _settings.LastRecovery = new HoldTestRecord { Channel = ch, Cells = plan.Cells, Volts = rest.Volts, Time = DateTime.Now };
            _settings.Save();
            Log($"Recovery charge complete. Rest voltage {rest.Volts:0.000} V. " +
                "Leave the cell disconnected for 24 h, then reconnect it and press Hold test.");
        }

        /// <summary>Constant current until the voltage reaches a target. Fails if it takes too long.</summary>
        private async Task ChargeToVoltageAsync(ChargePlan plan, double amps, double targetV, string label, TimeSpan limit, CancellationToken ct)
        {
            int ch = plan.Ch;
            await _drv!.SetCurrentAsync(ch, Dp832Driver.Snap(amps, _drv.CurrentStep));
            await EnsureOutputOnAsync(ch);
            var start = DateTime.Now;
            Log($"{label} at {amps * 1000:0} mA.");
            while (true)
            {
                await Task.Delay(1000, ct);
                var r = Sample(plan, checkTimeout: true);
                SetPhase($"{label} ({r.Volts:0.000} V)");
                if (r.Volts >= targetV) return;
                if (DateTime.Now - start > limit)
                    throw new InvalidOperationException(
                        $"The voltage did not reach {targetV:0.0} V within {limit.TotalMinutes:0} minutes. " +
                        "The cell is not taking charge and may be shorted inside: recycle it.");
            }
        }

        /// <summary>
        /// Takes the latest reading, adds it to the totals, updates the display and log file,
        /// and stops the charge if anything is wrong.
        /// </summary>
        private ChannelReading Sample(ChargePlan plan, bool checkTimeout)
        {
            int ch = plan.Ch;
            var now = DateTime.Now;

            if ((now - _latestTime).TotalSeconds > 5)
                throw new InvalidOperationException("No fresh readings from the supply for 5 s.");
            if ((now - _runOutputOnSince).TotalSeconds > 1.5 && !_outputsOn[ch - 1])
                throw new InvalidOperationException($"CH{ch} output went off (protection trip or front panel).");

            var r = _latest[ch - 1];
            double dtHours = (now - _chgLastSample).TotalHours;
            _chgLastSample = now;
            if (dtHours > 0 && dtHours < 10.0 / 3600)
            {
                _chgAh += r.Amps * dtHours;
                _chgWh += r.Watts * dtHours;
            }

            if (r.Volts > plan.VMax)
                throw new InvalidOperationException($"Battery voltage {r.Volts:0.000} V is above the safe limit of {plan.VMax:0.000} V.");
            if (checkTimeout && now - _chgStart > _chgTimeout)
                throw new TimeoutException($"Safety timeout of {plan.Hours} h reached before the charge finished.");

            ChgVoltsText.Text = $"Battery: {r.Volts:0.000} V";
            ChgAmpsText.Text = $"Current: {r.Amps:0.0000} A";
            ChgElapsedText.Text = $"Time: {now - _chgStart:hh\\:mm\\:ss}";
            ChgMahText.Text = $"Charge in: {_chgAh * 1000:0.0} mAh";
            ChgWhText.Text = $"Energy in: {_chgWh:0.000} Wh";

            if ((now - _chgLastCsv).TotalSeconds >= 5) WriteChargeCsv(r);
            return r;
        }

        private void SetPhase(string phase)
        {
            if (phase == _chgPhase) return;
            _chgPhase = phase;
            ChgPhaseText.Text = phase;
            WriteChargeCsv(_latest[(ChgChannelBox.SelectedIndex >= 0 ? ChgChannelBox.SelectedIndex : 0)]);
        }

        // =====================================================================
        // Hold test (after a recovery charge)
        // =====================================================================

        private async void ChgHold_Click(object sender, RoutedEventArgs e)
        {
            if (_drv == null || IsRunActive) return;
            var rec = _settings.LastRecovery;
            if (rec == null)
            {
                Warn("There is no recovery charge on record yet. Run the Li-ion recovery profile first.");
                return;
            }
            double hours = (DateTime.Now - rec.Time).TotalHours;
            if (MessageBox.Show(this,
                    $"Last recovery: CH{rec.Channel}, {rec.Cells} cell(s), {rec.Volts:0.000} V at {rec.Time:g} ({hours:0.0} h ago).\n\n" +
                    $"Connect the same cell to CH{rec.Channel} and press OK to measure it.",
                    "Hold test", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
                return;

            var panel = Panels[rec.Channel - 1];
            panel.SetLocked(true, "hold test");
            try
            {
                var probe = await ProbeAsync(rec.Channel, 4.20 * rec.Cells, CancellationToken.None);
                await _drv.SetOutputAsync(rec.Channel, false);
                double dropPerCell = (rec.Volts - probe.Volts) / rec.Cells;
                string verdict =
                    probe.OpenCircuit ? "No current flowed: is the cell connected?"
                    : hours < 12 ? "Less than 12 hours have passed; wait a full day for a meaningful result."
                    : dropPerCell > 0.1 ? "That is a large drop: the cell has high self-discharge. Recycle it."
                    : "The cell held its charge. As a rough guide, it can be used, but keep an eye on it.";
                string msg = $"Now {probe.Volts:0.000} V; it dropped {dropPerCell * 1000:0} mV per cell in {hours:0.0} h.\n\n{verdict}";
                Log($"Hold test: {probe.Volts:0.000} V, drop {dropPerCell * 1000:0} mV per cell in {hours:0.0} h.");
                MessageBox.Show(this, msg, "Hold test", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                Log($"! Hold test failed: {ex.Message}");
                try { await _drv!.SetOutputAsync(rec.Channel, false); } catch { }
            }
            finally
            {
                try { await panel.RefreshAsync(); } catch { }
                panel.SetLocked(false);
            }
        }

        // =====================================================================
        // Charge log file
        // =====================================================================

        private void OpenChargeCsv(ChargePlan plan)
        {
            try
            {
                Directory.CreateDirectory(_settings.LogFolder);
                string kind = plan.P.Method switch
                {
                    ChargeMethod.LiIonRecovery => "LiIonRecovery",
                    ChargeMethod.TimedCc => "NiMH",
                    ChargeMethod.CcCvFloat => "LeadAcid",
                    _ => plan.P.ChargeVPerCell switch { 3.60 => "LiFePO4", 4.35 => "LiHV", _ => "LiIon" }
                };
                string file = Path.Combine(_settings.LogFolder, $"Charge_{kind}_{plan.Cells}S_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
                _chgCsv = new StreamWriter(file, false, new UTF8Encoding(false));
                _chgCsv.WriteLine($"# {plan.P.Name}, {plan.Cells} cell(s), {plan.CapacityAh * 1000:0} mAh, CH{plan.Ch}");
                _chgCsv.WriteLine($"# {DescribePlan(plan)}");
                _chgCsv.WriteLine("Timestamp,Elapsed_s,Phase,Volts,Amps,Watts,Mode,mAh_in,Wh_in");
                _chgCsv.Flush();
                Log($"Charge log: {file}");
            }
            catch (Exception ex)
            {
                _chgCsv = null;
                Log($"! Could not open the charge log: {ex.Message}");
            }
        }

        private void WriteChargeCsv(ChannelReading r)
        {
            if (_chgCsv == null) return;
            var inv = CultureInfo.InvariantCulture;
            var now = DateTime.Now;
            try
            {
                _chgCsv.WriteLine(string.Join(",",
                    now.ToString("yyyy-MM-dd HH:mm:ss", inv),
                    (now - _chgStart).TotalSeconds.ToString("0.0", inv),
                    "\"" + _chgPhase.Replace("\"", "'") + "\"",
                    r.Volts.ToString("0.0000", inv), r.Amps.ToString("0.0000", inv), r.Watts.ToString("0.0000", inv),
                    r.Mode, (_chgAh * 1000).ToString("0.00", inv), _chgWh.ToString("0.0000", inv)));
                _chgCsv.Flush();
                _chgLastCsv = now;
            }
            catch { /* keep charging even if the log fails */ }
        }

        private void CloseChargeCsv()
        {
            _chgCsv?.Dispose();
            _chgCsv = null;
        }
    }
}
