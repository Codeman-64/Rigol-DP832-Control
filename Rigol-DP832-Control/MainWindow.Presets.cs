// Rigol DP832 Control - MainWindow.Presets.cs
// Stage 4a: named presets, the supply's own memory slots, CH1/CH2 tracking.
// Copyright (C) 2026 T. Carter
// Free software: GNU General Public License v3 or later (GPL-3.0-or-later). See LICENSE.

using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using Rigol_DP832_Control.Instrument;
using Rigol_DP832_Control.Services;

namespace Rigol_DP832_Control
{
    public partial class MainWindow
    {
        /// <summary>Called once from Window_Loaded.</summary>
        private void InitPresets()
        {
            for (int slot = 1; slot <= 10; slot++) MemSlotBox.Items.Add(slot);
            MemSlotBox.SelectedIndex = 0;
            RefreshPresetList();

            // When CH1 changes and tracking is on, CH2's settings change too: show them.
            foreach (var p in Panels) p.Applied += OnPanelApplied;

            // Keep the TRACK key's text and CH2's panel in step with the tracking state.
            TrackingCheck.Checked += (_, _) => UpdateTrackingVisual();
            TrackingCheck.Unchecked += (_, _) => UpdateTrackingVisual();
            UpdateTrackingVisual();
        }

        private void RefreshPresetList(string? select = null)
        {
            PresetList.Items.Clear();
            foreach (var p in _settings.Presets.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase))
                PresetList.Items.Add(p);
            if (select != null)
                PresetList.SelectedItem = PresetList.Items.Cast<Preset>().FirstOrDefault(p => p.Name == select);
        }

        /// <summary>Enables or disables the preset and memory buttons with the connection.</summary>
        private void SetPresetUi(bool connected)
        {
            PresetSaveButton.IsEnabled = connected;
            PresetRecallButton.IsEnabled = connected && !IsRunActive;
            MemSaveButton.IsEnabled = connected;
            MemRecallButton.IsEnabled = connected && !IsRunActive;
            TrackingCheck.IsEnabled = connected;
            if (!connected) TrackingCheck.IsChecked = false;
        }

        // =====================================================================
        // Presets saved in the app
        // =====================================================================

        private async void PresetSave_Click(object sender, RoutedEventArgs e)
        {
            if (_drv == null) return;
            string name = PresetNameBox.Text.Trim();
            if (name.Length == 0) { Warn("Type a name for the preset first."); return; }

            var existing = _settings.Presets.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.CurrentCultureIgnoreCase));
            if (existing != null &&
                MessageBox.Show(this, $"A preset called \"{existing.Name}\" already exists. Replace it?", "Presets",
                                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;

            try
            {
                // Read the real settings from the supply, not what is typed in the boxes.
                var preset = new Preset { Name = name };
                for (int ch = 1; ch <= 3; ch++)
                {
                    var (v, a) = await _drv.GetSetpointsAsync(ch);
                    var prot = await _drv.GetProtectionAsync(ch);
                    preset.Channels[ch - 1] = new PresetChannel
                    {
                        Volts = v, Amps = a,
                        OvpLevel = prot.OvpLevel, OvpOn = prot.OvpOn,
                        OcpLevel = prot.OcpLevel, OcpOn = prot.OcpOn,
                        OutputOn = _outputsOn[ch - 1]
                    };
                }
                if (existing != null) _settings.Presets.Remove(existing);
                _settings.Presets.Add(preset);
                _settings.Save();
                RefreshPresetList(name);
                Log($"Preset \"{name}\" saved.");
            }
            catch (Exception ex) { Log($"! Saving the preset failed: {ex.Message}"); }
        }

        private void PresetList_MouseDoubleClick(object sender, MouseButtonEventArgs e) => _ = RecallPresetAsync();

        private void PresetRecall_Click(object sender, RoutedEventArgs e) => _ = RecallPresetAsync();

        private async Task RecallPresetAsync()
        {
            if (_drv == null || IsRunActive) return;
            if (PresetList.SelectedItem is not Preset preset) { Warn("Pick a preset in the list first."); return; }
            bool restoreOutputs = PresetOutputsCheck.IsChecked == true;

            // Check all three channels against the limits before changing anything.
            for (int ch = 1; ch <= 3; ch++)
            {
                var pc = preset.Channels[ch - 1];
                var panel = Panels[ch - 1];
                if (pc.Volts > panel.MaxVoltage || pc.Amps > panel.MaxCurrent)
                {
                    Warn($"Preset \"{preset.Name}\" sets CH{ch} to {pc.Volts} V / {pc.Amps} A, " +
                         $"above the app limit of {panel.MaxVoltage} V / {panel.MaxCurrent} A. Nothing was changed.");
                    return;
                }
            }

            try
            {
                for (int ch = 1; ch <= 3; ch++)
                {
                    var pc = preset.Channels[ch - 1];

                    // Protection levels first, so the new settings are covered as soon as they apply.
                    await _drv.SetOvpLevelAsync(ch, pc.OvpLevel);
                    await _drv.SetOcpLevelAsync(ch, pc.OcpLevel);
                    await _drv.SetOvpEnabledAsync(ch, pc.OvpOn);
                    await _drv.SetOcpEnabledAsync(ch, pc.OcpOn);
                    await _drv.SetVoltageAsync(ch, pc.Volts);
                    await _drv.SetCurrentAsync(ch, pc.Amps);
                    if (restoreOutputs) await _drv.SetOutputAsync(ch, pc.OutputOn);
                    await Panels[ch - 1].RefreshAsync();
                }
                Log($"Preset \"{preset.Name}\" recalled{(restoreOutputs ? " including output states" : "")}.");
            }
            catch (Exception ex) { Log($"! Recalling the preset failed: {ex.Message}"); }
        }

        private void PresetDelete_Click(object sender, RoutedEventArgs e)
        {
            if (PresetList.SelectedItem is not Preset preset) return;
            if (MessageBox.Show(this, $"Delete the preset \"{preset.Name}\"?", "Presets",
                                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;
            _settings.Presets.Remove(preset);
            _settings.Save();
            RefreshPresetList();
            Log($"Preset \"{preset.Name}\" deleted.");
        }

        // =====================================================================
        // The supply's own memory (*SAV / *RCL)
        // =====================================================================

        private async void MemSave_Click(object sender, RoutedEventArgs e)
        {
            if (_drv == null || MemSlotBox.SelectedItem is not int slot) return;
            if (MessageBox.Show(this, $"Save the current settings into the supply's memory slot {slot}?\n\n" +
                                      "Anything already in that slot is replaced.", "Supply memory",
                                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;
            try
            {
                await _drv.SaveToMemoryAsync(slot);
                foreach (var err in await _scpi.DrainErrorsAsync()) Log($"! Supply error: {err}");
                Log($"Settings saved to supply memory slot {slot}.");
            }
            catch (Exception ex) { Log($"! Saving to slot {slot} failed: {ex.Message}"); }
        }

        private async void MemRecall_Click(object sender, RoutedEventArgs e)
        {
            if (_drv == null || IsRunActive || MemSlotBox.SelectedItem is not int slot) return;
            if (MessageBox.Show(this, $"Recall memory slot {slot}?\n\n" +
                                      "This changes the settings on all three channels.", "Supply memory",
                                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;
            try
            {
                await _drv.RecallFromMemoryAsync(slot);
                await Task.Delay(300);   // give the supply time to load the slot
                foreach (var err in await _scpi.DrainErrorsAsync()) Log($"! Supply error: {err}");
                foreach (var p in Panels) await p.RefreshAsync();
                Log("Note: the slot may change CH1/CH2 tracking; the tick box is not updated.");
                Log($"Supply memory slot {slot} recalled.");

                // A recalled slot may hold values above the app's limits: say so.
                for (int ch = 1; ch <= 3; ch++)
                {
                    var (v, a) = await _drv.GetSetpointsAsync(ch);
                    var panel = Panels[ch - 1];
                    if (v > panel.MaxVoltage || a > panel.MaxCurrent)
                        Log($"! CH{ch} is now {v} V / {a} A, above the app limit of {panel.MaxVoltage} V / {panel.MaxCurrent} A.");
                }
            }
            catch (Exception ex) { Log($"! Recalling slot {slot} failed: {ex.Message}"); }
        }

        // =====================================================================
        // CH1/CH2 tracking
        // =====================================================================

        private async void Tracking_Click(object sender, RoutedEventArgs e)
        {
            if (_drv == null) return;
            bool on = TrackingCheck.IsChecked == true;
            try
            {
                if (on)
                {
                    // The supply does not copy CH1's setting to CH2 when tracking turns on; it only
                    // mirrors later changes. Copy it here so the two really match from the start.
                    double v = Ch1Panel.AppliedVolts;
                    if (v > Ch2Panel.MaxVoltage)
                    {
                        Warn($"CH1 is set to {v} V, above CH2's app limit of {Ch2Panel.MaxVoltage} V. Tracking was not turned on.");
                        TrackingCheck.IsChecked = false;
                        return;
                    }
                    await _drv.SetVoltageAsync(2, v);
                }
                await _drv.SetTrackingAsync(on);
                await Ch2Panel.RefreshAsync();   // show what the supply now holds for CH2
                Log($"CH1/CH2 tracking {(on ? $"ON: CH2 set to CH1's {Ch1Panel.AppliedVolts.ToString(_drv.VoltageFormat)} V and now follows it" : "OFF")}.");
            }
            catch (Exception ex)
            {
                Log($"! Tracking change failed: {ex.Message}");
                TrackingCheck.IsChecked = !on;
            }
        }

        /// <summary>TRACK key says ON/OFF; CH2's voltage box is locked while it follows CH1.</summary>
        private void UpdateTrackingVisual()
        {
            bool on = TrackingCheck.IsChecked == true;
            TrackText.Text = on ? "TRACK ON" : "TRACK OFF";
            TrackingCheck.ToolTip = on
                ? "Tracking is ON: CH2's voltage setting follows CH1. Click to turn it off."
                : "Tracking is OFF. Click to make CH2's voltage setting follow CH1.";
            Ch2Panel.SetTracked(on);
        }

        private async void OnPanelApplied(int ch)
        {
            if (_drv == null || TrackingCheck.IsChecked != true || ch > 2) return;
            try
            {
                if (ch == 1)
                {
                    // Make sure CH2 really follows CH1's new setting, then show what it holds.
                    double v = Ch1Panel.AppliedVolts;
                    if (v <= Ch2Panel.MaxVoltage) await _drv.SetVoltageAsync(2, v);
                    else Log($"! CH1 set to {v} V, above CH2's app limit of {Ch2Panel.MaxVoltage} V; CH2 was not changed.");
                }
                await Panels[ch == 1 ? 1 : 0].RefreshAsync();
            }
            catch { /* poll loop will report link trouble */ }
        }
    }
}
