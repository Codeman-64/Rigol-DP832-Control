// Rigol DP832 Control - MainWindow.Automation.cs
// Stage 4a: sequencer (list of V / I / time steps) and ramp (voltage or current sweep).
// Copyright (C) 2026 T. Carter
// Free software: GNU General Public License v3 or later (GPL-3.0-or-later). See LICENSE.

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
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
        private readonly ObservableCollection<SequenceStep> _steps = new();
        private readonly ObservableCollection<RampPoint> _rampPoints = new();

        /// <summary>Set while a sequence or ramp is running. Only one can run at a time.</summary>
        private CancellationTokenSource? _runCts;
        private Task? _runTask;
        private DateTime _runOutputOnSince;
        private string _rampSetUnit = "V";

        private bool IsRunActive => _runCts != null;

        /// <summary>Called once from Window_Loaded.</summary>
        private void InitAutomation()
        {
            foreach (var st in _settings.LastSequence) _steps.Add(st);
            if (_steps.Count == 0)
            {
                _steps.Add(new SequenceStep { Volts = 1, Amps = 0.1, Seconds = 2 });
                _steps.Add(new SequenceStep { Volts = 3, Amps = 0.1, Seconds = 2 });
                _steps.Add(new SequenceStep { Volts = 5, Amps = 0.1, Seconds = 2 });
            }
            SeqGrid.ItemsSource = _steps;
            _steps.CollectionChanged += (_, _) => SaveSequenceSetting();
            UpdateSequenceTotal();

            RampGrid.ItemsSource = _rampPoints;
            UpdateRampLabels();
        }

        // =====================================================================
        // Shared run control
        // =====================================================================

        private void RunStop_Click(object sender, RoutedEventArgs e) => StopRun("Stopped by user.");

        /// <summary>Asks a running sequence or ramp to stop. Safe to call when nothing is running.</summary>
        private void StopRun(string reason)
        {
            if (_runCts == null) return;
            _stopReason = reason;
            _runCts.Cancel();
        }
        private string _stopReason = "";

        /// <summary>Waits for a running sequence or ramp to finish stopping.</summary>
        private async Task StopRunAndWaitAsync(string reason)
        {
            StopRun(reason);
            if (_runTask != null)
            {
                try { await _runTask; } catch { /* already reported */ }
            }
        }

        private void SetRunUi(bool running)
        {
            bool connected = _drv != null;
            SeqStartButton.IsEnabled = connected && !running;
            RampStartButton.IsEnabled = connected && !running;
            SeqStopButton.IsEnabled = running;
            RampStopButton.IsEnabled = running;
            SeqChannelBox.IsEnabled = RampChannelBox.IsEnabled = !running;
            SeqGrid.IsReadOnly = running;
            PresetRecallButton.IsEnabled = connected && !running;
            MemRecallButton.IsEnabled = connected && !running;
            ChgCheckButton.IsEnabled = connected && !running;
            ChgStartButton.IsEnabled = connected && !running;
            ChgHoldButton.IsEnabled = connected && !running;
            ChgStopButton.IsEnabled = running;
            ChgChannelBox.IsEnabled = ChgProfileBox.IsEnabled = !running;
        }

        /// <summary>
        /// Waits the given time in small slices. Stops early if cancelled, or if the output
        /// was turned off by something else (protection trip, front panel).
        /// </summary>
        private async Task WaitWatchingAsync(double seconds, int ch, CancellationToken ct)
        {
            var end = DateTime.Now.AddSeconds(seconds);
            while (DateTime.Now < end)
            {
                ct.ThrowIfCancellationRequested();
                // Allow ~1.5 s after switching on for the poll loop to see the new state.
                if ((DateTime.Now - _runOutputOnSince).TotalSeconds > 1.5 && !_outputsOn[ch - 1])
                    throw new InvalidOperationException(
                        $"CH{ch} output went off (protection trip or front panel).");
                double left = (end - DateTime.Now).TotalMilliseconds;
                await Task.Delay((int)Math.Clamp(left, 1, 100), ct);
            }
        }

        private async Task EnsureOutputOnAsync(int ch)
        {
            if (!_outputsOn[ch - 1])
            {
                await _drv!.SetOutputAsync(ch, true);
                _outputsOn[ch - 1] = true;
                _runOutputOnSince = DateTime.Now;
            }
        }

        // =====================================================================
        // Sequencer
        // =====================================================================

        private async void SeqStart_Click(object sender, RoutedEventArgs e)
        {
            if (_drv == null || IsRunActive) return;
            SeqGrid.CommitEdit(DataGridEditingUnit.Row, true);

            int ch = SeqChannelBox.SelectedIndex + 1;
            var panel = Panels[ch - 1];

            if (_steps.Count == 0) { Warn("Add at least one step first."); return; }
            if (!int.TryParse(SeqRepeatBox.Text.Trim(), out int repeats) || repeats < 0 || repeats > 100000)
            { Warn("Repeat must be a whole number from 0 to 100000 (0 = until stopped)."); return; }

            // Check every step against the channel's limits before starting.
            for (int i = 0; i < _steps.Count; i++)
            {
                var st = _steps[i];
                if (st.Volts < 0 || st.Volts > panel.MaxVoltage)
                { Warn($"Step {i + 1}: volts must be 0 to {panel.MaxVoltage:0.###} V on CH{ch}."); return; }
                if (st.Amps < 0 || st.Amps > panel.MaxCurrent)
                { Warn($"Step {i + 1}: amps must be 0 to {panel.MaxCurrent:0.###} A on CH{ch}."); return; }
                if (st.Seconds < 0.1 || st.Seconds > 86400)
                { Warn($"Step {i + 1}: seconds must be 0.1 to 86400."); return; }
            }

            bool endOff = SeqEndBox.SelectedIndex == 0;
            _runCts = new CancellationTokenSource();
            _stopReason = "";
            _runTask = RunSequenceAsync(ch, _steps.ToList(), repeats, endOff, _runCts.Token);
            await _runTask;
        }

        private async Task RunSequenceAsync(int ch, List<SequenceStep> steps, int repeats, bool endOff, CancellationToken ct)
        {
            var panel = Panels[ch - 1];
            panel.SetLocked(true, "sequencer");
            SetRunUi(true);
            bool failed = false;
            Log($"Sequence started on CH{ch}: {steps.Count} steps, " +
                (repeats == 0 ? "repeating until stopped." : $"{repeats} time(s)."));

            try
            {
                for (int pass = 1; repeats == 0 || pass <= repeats; pass++)
                {
                    for (int i = 0; i < steps.Count; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        var st = steps[i];
                        SeqGrid.SelectedIndex = i;
                        SeqGrid.ScrollIntoView(SeqGrid.SelectedItem);
                        SeqStatusText.Text = $"Pass {pass}{(repeats > 0 ? $" of {repeats}" : "")}, step {i + 1} of {steps.Count}: " +
                                             $"{st.Volts:0.###} V, {st.Amps:0.####} A for {st.Seconds:0.#} s";

                        await _drv!.SetVoltageAsync(ch, Dp832Driver.Snap(st.Volts, _drv.VoltageStep));
                        await _drv.SetCurrentAsync(ch, Dp832Driver.Snap(st.Amps, _drv.CurrentStep));
                        await EnsureOutputOnAsync(ch);
                        await panel.RefreshAsync();

                        await WaitWatchingAsync(st.Seconds, ch, ct);
                    }
                }
                Log($"Sequence on CH{ch} finished.");
            }
            catch (OperationCanceledException)
            {
                failed = true;
                Log($"Sequence on CH{ch} stopped. {_stopReason}");
            }
            catch (Exception ex)
            {
                failed = true;
                Log($"! Sequence on CH{ch} aborted: {ex.Message}");
            }
            finally
            {
                // Stopped or failed: always turn the output off. Finished: follow the "At end" choice.
                if ((failed || endOff) && _drv != null)
                {
                    try { await _drv.SetOutputAsync(ch, false); Log($"CH{ch} output OFF (end of sequence)."); }
                    catch (Exception ex) { Log($"! Could not turn CH{ch} off: {ex.Message}"); }
                }
                try { await panel.RefreshAsync(); } catch { /* may be disconnecting */ }
                panel.SetLocked(false);
                _runCts = null;
                _runTask = null;
                SetRunUi(false);
                SeqStatusText.Text = failed ? "Stopped" : "Finished";
            }
        }

        private void SeqAdd_Click(object sender, RoutedEventArgs e)
        {
            var last = _steps.LastOrDefault();
            var step = last == null
                ? new SequenceStep()
                : new SequenceStep { Volts = last.Volts, Amps = last.Amps, Seconds = last.Seconds };
            int at = SeqGrid.SelectedIndex >= 0 ? SeqGrid.SelectedIndex + 1 : _steps.Count;
            _steps.Insert(at, step);
            SeqGrid.SelectedIndex = at;
        }

        private void SeqRemove_Click(object sender, RoutedEventArgs e)
        {
            int i = SeqGrid.SelectedIndex;
            if (i < 0) return;
            _steps.RemoveAt(i);
            SeqGrid.SelectedIndex = Math.Min(i, _steps.Count - 1);
        }

        private void SeqUp_Click(object sender, RoutedEventArgs e)
        {
            int i = SeqGrid.SelectedIndex;
            if (i <= 0) return;
            _steps.Move(i, i - 1);
            SeqGrid.SelectedIndex = i - 1;
        }

        private void SeqDown_Click(object sender, RoutedEventArgs e)
        {
            int i = SeqGrid.SelectedIndex;
            if (i < 0 || i >= _steps.Count - 1) return;
            _steps.Move(i, i + 1);
            SeqGrid.SelectedIndex = i + 1;
        }

        private void SeqGrid_CellEditEnding(object? sender, DataGridCellEditEndingEventArgs e)
        {
            // Let the edit land in the step first, then save and update the total time.
            Dispatcher.BeginInvoke(new Action(() => { SaveSequenceSetting(); }),
                                   System.Windows.Threading.DispatcherPriority.Background);
        }

        private void SaveSequenceSetting()
        {
            _settings.LastSequence = _steps.ToList();
            _settings.Save();
            UpdateSequenceTotal();
        }

        private void UpdateSequenceTotal()
        {
            double total = _steps.Sum(s => s.Seconds);
            SeqTotalText.Text = $"{_steps.Count} steps\n{TimeSpan.FromSeconds(total):hh\\:mm\\:ss} per pass";
        }

        private void SeqSave_Click(object sender, RoutedEventArgs e)
        {
            SeqGrid.CommitEdit(DataGridEditingUnit.Row, true);
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "Sequence (*.json)|*.json",
                FileName = "sequence.json",
                InitialDirectory = _settings.LogFolder
            };
            if (dlg.ShowDialog(this) != true) return;
            try
            {
                File.WriteAllText(dlg.FileName,
                    JsonSerializer.Serialize(_steps.ToList(), new JsonSerializerOptions { WriteIndented = true }));
                Log($"Sequence saved: {dlg.FileName}");
            }
            catch (Exception ex) { Warn($"Could not save the sequence.\n\n{ex.Message}"); }
        }

        private void SeqOpen_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Filter = "Sequence (*.json)|*.json",
                InitialDirectory = _settings.LogFolder
            };
            if (dlg.ShowDialog(this) != true) return;
            try
            {
                var list = JsonSerializer.Deserialize<List<SequenceStep>>(File.ReadAllText(dlg.FileName));
                if (list == null || list.Count == 0) { Warn("That file has no steps."); return; }
                _steps.Clear();
                foreach (var st in list) _steps.Add(st);
                Log($"Sequence opened: {dlg.FileName} ({list.Count} steps)");
            }
            catch (Exception ex) { Warn($"Could not open the sequence.\n\n{ex.Message}"); }
        }

        // =====================================================================
        // Ramp
        // =====================================================================

        private bool RampIsCurrent => RampModeBox.SelectedIndex == 1;

        private void RampMode_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (IsLoaded) UpdateRampLabels();
        }

        private void UpdateRampLabels()
        {
            string u = RampIsCurrent ? "A" : "V";
            RampStartLabel.Text = $"Start ({u})";
            RampStopLabel.Text = $"Stop ({u})";
            RampStepLabel.Text = $"Step ({u})";
            RampFixedLabel.Text = RampIsCurrent ? "Voltage limit (V)" : "Current limit (A)";
        }

        private async void RampStart_Click(object sender, RoutedEventArgs e)
        {
            if (_drv == null || IsRunActive) return;
            int ch = RampChannelBox.SelectedIndex + 1;
            var panel = Panels[ch - 1];
            bool isCurrent = RampIsCurrent;
            double maxSweep = isCurrent ? panel.MaxCurrent : panel.MaxVoltage;
            double maxFixed = isCurrent ? panel.MaxVoltage : panel.MaxCurrent;
            string u = isCurrent ? "A" : "V";
            string fu = isCurrent ? "V" : "A";

            if (!ReadBox(RampStartBox, out double start) || start < 0 || start > maxSweep)
            { Warn($"Start must be 0 to {maxSweep:0.###} {u}."); return; }
            if (!ReadBox(RampStopBox, out double stop) || stop < 0 || stop > maxSweep)
            { Warn($"Stop must be 0 to {maxSweep:0.###} {u}."); return; }
            if (!ReadBox(RampStepBox, out double step) || step <= 0)
            { Warn($"Step must be greater than 0 {u}."); return; }
            if (!ReadBox(RampDwellBox, out double dwell) || dwell < 0.1 || dwell > 3600)
            { Warn("Dwell must be 0.1 to 3600 seconds."); return; }
            if (!ReadBox(RampFixedBox, out double fixedVal) || fixedVal < 0 || fixedVal > maxFixed)
            { Warn($"{RampFixedLabel.Text} must be 0 to {maxFixed:0.###} {fu}."); return; }

            double fine = isCurrent ? _drv.CurrentStep : _drv.VoltageStep;
            if (step < fine) { Warn($"Step must be at least {fine} {u} (the supply's resolution)."); return; }

            // Build the list of set points.
            var points = new List<double>();
            int dir = stop >= start ? 1 : -1;
            int count = (int)Math.Floor(Math.Abs(stop - start) / step + 1e-9) + 1;
            if (count > 10000) { Warn("That makes more than 10,000 points. Use a bigger step."); return; }
            for (int i = 0; i < count; i++) points.Add(Dp832Driver.Snap(start + dir * i * step, fine));
            if (Math.Abs(points[^1] - stop) > fine / 2) points.Add(Dp832Driver.Snap(stop, fine));
            if (RampBackCheck.IsChecked == true)
                points.AddRange(points.Take(points.Count - 1).Reverse().ToList());

            _rampPoints.Clear();
            _rampSetUnit = u;
            RampSetColumn.Header = $"Set ({u})";

            _runCts = new CancellationTokenSource();
            _stopReason = "";
            _runTask = RunRampAsync(ch, isCurrent, points, fixedVal, dwell, RampOffCheck.IsChecked == true, _runCts.Token);
            await _runTask;
        }

        private async Task RunRampAsync(int ch, bool isCurrent, List<double> points, double fixedVal,
                                        double dwell, bool endOff, CancellationToken ct)
        {
            var panel = Panels[ch - 1];
            panel.SetLocked(true, "ramp");
            SetRunUi(true);
            bool failed = false;
            string u = isCurrent ? "A" : "V";
            Log($"Ramp started on CH{ch}: {(isCurrent ? "current" : "voltage")} {points[0]} to {points.Max()} {u}, " +
                $"{points.Count} points, {dwell} s each.");

            try
            {
                // Fixed value first, then the first set point, then output on.
                if (isCurrent)
                {
                    await _drv!.SetVoltageAsync(ch, Dp832Driver.Snap(fixedVal, _drv.VoltageStep));
                    await _drv.SetCurrentAsync(ch, points[0]);
                }
                else
                {
                    await _drv!.SetCurrentAsync(ch, Dp832Driver.Snap(fixedVal, _drv.CurrentStep));
                    await _drv.SetVoltageAsync(ch, points[0]);
                }
                await EnsureOutputOnAsync(ch);

                for (int i = 0; i < points.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    double p = points[i];
                    if (isCurrent) await _drv.SetCurrentAsync(ch, p);
                    else await _drv.SetVoltageAsync(ch, p);
                    if (i % 10 == 0) await panel.RefreshAsync();

                    RampStatusText.Text = $"Point {i + 1} of {points.Count}: set {p.ToString(isCurrent ? _drv.CurrentFormat : _drv.VoltageFormat)} {u}";
                    await WaitWatchingAsync(dwell, ch, ct);

                    var r = await _drv.ReadChannelAsync(ch);
                    _rampPoints.Add(new RampPoint
                    {
                        Index = i + 1, Set = p, Volts = r.Volts, Amps = r.Amps, Watts = r.Watts, Mode = r.Mode
                    });
                    RampGrid.ScrollIntoView(_rampPoints[^1]);
                }
                Log($"Ramp on CH{ch} finished: {_rampPoints.Count} points measured.");
            }
            catch (OperationCanceledException)
            {
                failed = true;
                Log($"Ramp on CH{ch} stopped after {_rampPoints.Count} points. {_stopReason}");
            }
            catch (Exception ex)
            {
                failed = true;
                Log($"! Ramp on CH{ch} aborted: {ex.Message}");
            }
            finally
            {
                if ((failed || endOff) && _drv != null)
                {
                    try { await _drv.SetOutputAsync(ch, false); Log($"CH{ch} output OFF (end of ramp)."); }
                    catch (Exception ex) { Log($"! Could not turn CH{ch} off: {ex.Message}"); }
                }
                try { await panel.RefreshAsync(); } catch { /* may be disconnecting */ }
                panel.SetLocked(false);
                _runCts = null;
                _runTask = null;
                SetRunUi(false);
                RampStatusText.Text = (failed ? "Stopped" : "Finished") + $" - {_rampPoints.Count} points";
            }
        }

        private void RampClear_Click(object sender, RoutedEventArgs e)
        {
            if (!IsRunActive) _rampPoints.Clear();
        }

        private void RampExport_Click(object sender, RoutedEventArgs e)
        {
            if (_rampPoints.Count == 0) { Warn("There are no ramp results to export yet."); return; }
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "CSV file (*.csv)|*.csv",
                FileName = $"DP832_ramp_{DateTime.Now:yyyyMMdd_HHmmss}.csv",
                InitialDirectory = _settings.LogFolder
            };
            if (dlg.ShowDialog(this) != true) return;
            try
            {
                var inv = CultureInfo.InvariantCulture;
                var sb = new StringBuilder();
                sb.AppendLine($"Point,Set_{_rampSetUnit},Measured_V,Measured_A,Measured_W,Mode");
                foreach (var p in _rampPoints)
                    sb.AppendLine(string.Join(",",
                        p.Index.ToString(inv), p.Set.ToString("0.0000", inv), p.Volts.ToString("0.0000", inv),
                        p.Amps.ToString("0.0000", inv), p.Watts.ToString("0.0000", inv), p.Mode));
                File.WriteAllText(dlg.FileName, sb.ToString());
                Log($"Ramp results saved: {dlg.FileName}");
            }
            catch (Exception ex) { Warn($"Could not save the file.\n\n{ex.Message}"); }
        }

        // =====================================================================
        // Small helpers
        // =====================================================================

        private static bool ReadBox(TextBox box, out double value) =>
            double.TryParse(box.Text.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out value) ||
            double.TryParse(box.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);

        private void Warn(string message) =>
            MessageBox.Show(this, message, "Rigol DP832 Control", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}
