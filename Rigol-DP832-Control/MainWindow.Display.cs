// Rigol DP832 Control - MainWindow.Display.cs
// The supply's own screen: display mode, screen on/off, and messages shown on it.
// Copyright (C) 2026 T. Carter
// Free software: GNU General Public License v3 or later (GPL-3.0-or-later). See LICENSE.

using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Rigol_DP832_Control.Instrument;

namespace Rigol_DP832_Control
{
    public partial class MainWindow
    {
        /// <summary>Called once from Window_Loaded.</summary>
        private void InitDisplay()
        {
            ChargeMessageCheck.IsChecked = _settings.ShowChargeMessage;
            UpdateScreenTextCount();
        }

        private void SetDisplayUi(bool connected)
        {
            DispModeButton.IsEnabled = ScreenOffButton.IsEnabled = ScreenOnButton.IsEnabled = connected;
            DispChannelButton.IsEnabled = connected;
            ScreenShowButton.IsEnabled = ScreenClearButton.IsEnabled = connected;
        }

        /// <summary>
        /// Runs one screen command and reports any error the supply logs.
        /// Returns false if the supply rejected it.
        /// </summary>
        private async Task<bool> DisplayCommandAsync(Func<Task> action, string done)
        {
            if (_drv == null) return false;
            try
            {
                await action();
                var errors = await _scpi.DrainErrorsAsync();
                foreach (var err in errors) Log($"! Supply error: {err}");
                if (errors.Count > 0) return false;
                Log(done);
                return true;
            }
            catch (Exception ex)
            {
                Log($"! {ex.Message}");
                return false;
            }
        }

        private async void DispMode_Click(object sender, RoutedEventArgs e)
        {
            if (DispModeBox.SelectedItem is not ComboBoxItem item || item.Tag is not string mode) return;
            bool ok = await DisplayCommandAsync(() => _drv!.SetDisplayModeAsync(mode), $"Supply display mode: {item.Content}.");
            if (!ok)
                Warn($"The supply did not accept the {item.Content} display mode.\n\n" +
                     $"Its firmware ({_info?.Firmware ?? "unknown"}) may be older than that feature. " +
                     "A firmware update from Rigol may add it.");
        }

        private async void DispChannel_Click(object sender, RoutedEventArgs e)
        {
            int ch = DispChannelBox.SelectedIndex + 1;
            await DisplayCommandAsync(() => _drv!.SelectChannelAsync(ch), $"CH{ch} selected on the supply.");
        }

        private async void ScreenOff_Click(object sender, RoutedEventArgs e) =>
            await DisplayCommandAsync(() => _drv!.SetScreenAsync(false), "Supply screen turned off.");

        private async void ScreenOn_Click(object sender, RoutedEventArgs e) =>
            await DisplayCommandAsync(() => _drv!.SetScreenAsync(true), "Supply screen turned on.");

        private void ScreenText_Changed(object sender, TextChangedEventArgs e) => UpdateScreenTextCount();

        private void UpdateScreenTextCount() =>
            ScreenTextCount.Text = $"{ScreenTextBox.Text.Length} / {Dp832Driver.MaxScreenText}";

        private async void ScreenShow_Click(object sender, RoutedEventArgs e)
        {
            string text = ScreenTextBox.Text.Trim();
            if (text.Length == 0) { Warn("Type a message first."); return; }
            if (text.Any(c => c > 126 || c < 32 || c == '"'))
            {
                Warn("Use plain letters, digits and punctuation only (no double quotes or special symbols).");
                return;
            }

            int? x = null, y = null;
            if (ScreenXBox.Text.Trim().Length > 0)
            {
                if (!int.TryParse(ScreenXBox.Text.Trim(), out int xv) || xv < 0 || xv > 320)
                { Warn("X must be a whole number from 0 to 320, or empty."); return; }
                x = xv;
            }
            if (ScreenYBox.Text.Trim().Length > 0)
            {
                if (x == null) { Warn("Give an X value as well, or leave both empty."); return; }
                if (!int.TryParse(ScreenYBox.Text.Trim(), out int yv) || yv < 0 || yv > 240)
                { Warn("Y must be a whole number from 0 to 240, or empty."); return; }
                y = yv;
            }

            await DisplayCommandAsync(() => _drv!.ShowTextAsync(text, x, y), $"Message shown on the supply: \"{text}\".");
        }

        private async void ScreenClear_Click(object sender, RoutedEventArgs e) =>
            await DisplayCommandAsync(() => _drv!.ClearTextAsync(), "Message cleared from the supply's screen.");

        private void ChargeMessage_Click(object sender, RoutedEventArgs e)
        {
            _settings.ShowChargeMessage = ChargeMessageCheck.IsChecked == true;
            _settings.Save();
        }

        // =====================================================================
        // Used by the charger
        // =====================================================================

        /// <summary>Puts a short warning on the supply's screen during a charge (if enabled). Never fails the charge.</summary>
        private async Task ShowChargeMessageAsync(string text)
        {
            if (_drv == null || !_settings.ShowChargeMessage) return;
            try { await _drv.ShowTextAsync(text); }
            catch (Exception ex) { Log($"! Could not show the charge message on the supply: {ex.Message}"); }
        }

        private async Task ClearChargeMessageAsync()
        {
            if (_drv == null || !_settings.ShowChargeMessage) return;
            try { await _drv.ClearTextAsync(); }
            catch { /* not important */ }
        }
    }
}
