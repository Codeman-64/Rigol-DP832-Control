// Rigol DP832 Control - ChannelPanel.xaml.cs
// One output channel: live readings, set values, OVP/OCP, output on/off.
// Copyright (C) 2026 T. Carter
// Free software: GNU General Public License v3 or later (GPL-3.0-or-later). See LICENSE.

using System;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Rigol_DP832_Control.Instrument;

namespace Rigol_DP832_Control
{
    public partial class ChannelPanel : UserControl
    {
        /// <summary>Background of a box that has been edited but not applied yet (dark amber).</summary>
        private static readonly Brush PendingBrush = new SolidColorBrush(Color.FromRgb(0x4A, 0x3A, 0x00));

        /// <summary>The screen background (black, like the DP832).</summary>
        private static readonly Color ScreenBg = Colors.Black;

        private string _lastMode = "CV";

        private Dp832Driver? _drv;
        private ChannelSpec _spec = Dp832Driver.Specs[0];
        private Action<string> _log = _ => { };
        private bool _outputOn;
        private bool _loading;
        private bool _ovpTripped, _ocpTripped;

        /// <summary>Software limits set in the Limits tab.</summary>
        public double SoftMaxVoltage { get; private set; } = double.MaxValue;
        public double SoftMaxCurrent { get; private set; } = double.MaxValue;

        /// <summary>Highest voltage the app will set on this channel (supply range and app limit).</summary>
        public double MaxVoltage => Math.Min(_spec.MaxVoltage, SoftMaxVoltage);

        /// <summary>Highest current the app will set on this channel (supply range and app limit).</summary>
        public double MaxCurrent => Math.Min(_spec.MaxCurrent, SoftMaxCurrent);

        /// <summary>Raised after the user applies new values on this panel. The argument is the channel number.</summary>
        public event Action<int>? Applied;

        private bool _locked;
        private bool _tracked;
        private string _lockReason = "";

        public ChannelPanel()
        {
            InitializeComponent();
        }

        /// <summary>Sets the channel this panel shows. Call once at start-up.</summary>
        public void SetChannel(ChannelSpec spec)
        {
            _spec = spec;
            NameText.Text = spec.Name;
            // "30 V / 3 A" -> "30V" over "3A", like the front panel.
            string[] parts = spec.Rating.Replace(" ", "").Split('/');
            RatingTopText.Text = parts.Length > 0 ? parts[0] : spec.Rating;
            RatingBottomText.Text = parts.Length > 1 ? parts[1] : "";
            NameText.Text = spec.Number.ToString();
            ShowZeros();
        }

        /// <summary>
        /// Draws the whole panel in the channel colour: bright for live values, a dimmer shade
        /// for idle text and borders, and a faint "ghost" for the unlit segments.
        /// </summary>
        public void SetAccent(Color c)
        {
            Resources["Bright"] = new SolidColorBrush(c);
            Resources["Dim"] = new SolidColorBrush(Blend(c, ScreenBg, 0.50));
            Resources["Ghost"] = new SolidColorBrush(Blend(c, ScreenBg, 0.10));
            SetOutputVisual(_outputOn);   // re-apply the header / digit colours
        }

        /// <summary>Mixes a colour toward the background: amount 1 = the colour, 0 = the background.</summary>
        private static Color Blend(Color c, Color bg, double amount) => Color.FromRgb(
            (byte)(bg.R + (c.R - bg.R) * amount),
            (byte)(bg.G + (c.G - bg.G) * amount),
            (byte)(bg.B + (c.B - bg.B) * amount));

        /// <summary>Sets the app's software limits for this channel.</summary>
        public void SetSoftLimits(double maxVolts, double maxAmps)
        {
            SoftMaxVoltage = maxVolts;
            SoftMaxCurrent = maxAmps;
            UpdateLimitText();
        }

        /// <summary>Connects the panel to a driver after the supply is connected.</summary>
        public async Task AttachAsync(Dp832Driver drv, Action<string> log)
        {
            _drv = drv;
            _log = log;
            var (v, a) = await drv.GetSetpointsAsync(_spec.Number);
            var prot = await drv.GetProtectionAsync(_spec.Number);
            ShowSetpoints(v, a);
            ShowProtection(prot);
            ShowZeros();
            if (v > MaxVoltage || a > MaxCurrent)
                _log($"! {_spec.Name} is set to {v} V / {a} A, above the app limit of {MaxVoltage} V / {MaxCurrent} A.");
            IsEnabled = true;
        }

        /// <summary>Re-reads the set values and protection settings from the supply.</summary>
        public async Task RefreshAsync()
        {
            if (_drv == null) return;
            var (v, a) = await _drv.GetSetpointsAsync(_spec.Number);
            var prot = await _drv.GetProtectionAsync(_spec.Number);
            ShowSetpoints(v, a);
            ShowProtection(prot);
        }

        /// <summary>
        /// Locks the inputs while the sequencer or ramp controls this channel.
        /// Readings keep updating; STOP / Esc still work from the main window.
        /// </summary>
        public void SetLocked(bool locked, string reason = "")
        {
            _locked = locked;
            _lockReason = reason;
            InputGrid.IsEnabled = !locked;
            ButtonGrid.IsEnabled = !locked;
            UpdateLimitText();
        }

        /// <summary>
        /// CH2 while CH1/CH2 tracking is on: its voltage follows CH1, so its Set V box is locked
        /// and the panel says so.
        /// </summary>
        public void SetTracked(bool tracked)
        {
            _tracked = tracked;
            SetVoltsBox.IsEnabled = !tracked;
            UpdateLimitText();
        }

        private void UpdateLimitText()
        {
            LimitText.Text =
                _locked ? $"Controlled by {_lockReason}" :
                _tracked ? $"V follows CH1 (tracking). App limit: {MaxCurrent:0.###} A" :
                $"App limit: {MaxVoltage:0.###} V, {MaxCurrent:0.###} A";
        }

        /// <summary>Disconnects the panel and blanks the readings.</summary>
        public void Detach()
        {
            _drv = null;
            IsEnabled = false;
            ShowZeros();
            SetMode("OFF");
            SetOutputVisual(false);
            ShowTrips(false, false);
            SetLocked(false);
        }

        /// <summary>Updates the live readings. Called by the poll loop.</summary>
        public void ShowReading(ChannelReading r)
        {
            if (_drv == null) return;
            VoltsText.Text = r.Volts.ToString(VoltsFormat, CultureInfo.InvariantCulture);
            AmpsText.Text  = r.Amps.ToString(AmpsFormat, CultureInfo.InvariantCulture);
            WattsText.Text = r.Watts.ToString("00.000", CultureInfo.InvariantCulture);
            SetMode(r.Mode);
            SetOutputVisual(r.OutputOn);
        }

        /// <summary>Shows or hides the trip banner. Returns true if a trip is new.</summary>
        public bool ShowTrips(bool ovp, bool ocp)
        {
            bool isNew = (ovp && !_ovpTripped) || (ocp && !_ocpTripped);
            _ovpTripped = ovp;
            _ocpTripped = ocp;
            if (ovp || ocp)
            {
                TripText.Text = (ovp && ocp) ? "OVP + OCP TRIPPED" : ovp ? "OVP TRIPPED" : "OCP TRIPPED";
                TripBanner.Visibility = Visibility.Visible;
            }
            else
            {
                TripBanner.Visibility = Visibility.Collapsed;
            }
            return isNew;
        }

        // ---------- Applying set values ----------

        private void Apply_Click(object sender, RoutedEventArgs e) => _ = ApplyAsync();

        private void SetBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                _ = ApplyAsync();
                e.Handled = true;
            }
        }

        private async Task ApplyAsync()
        {
            if (_drv == null) return;

            if (!TryReadBox(SetVoltsBox, out double v) || v < 0 || v > MaxVoltage)
            {
                Warn($"{_spec.Name} voltage must be between 0 and {MaxVoltage:0.###} V.");
                return;
            }
            if (!TryReadBox(SetAmpsBox, out double a) || a < 0 || a > MaxCurrent)
            {
                Warn($"{_spec.Name} current must be between 0 and {MaxCurrent:0.###} A.");
                return;
            }
            if (!TryReadBox(OvpBox, out double ovp) || ovp < _drv.Info.OvpMinimum || ovp > _spec.OvpMax)
            {
                Warn($"{_spec.Name} OVP level must be between {_drv.Info.OvpMinimum} and {_spec.OvpMax} V.");
                return;
            }
            if (!TryReadBox(OcpBox, out double ocp) || ocp < 0.001 || ocp > _spec.OcpMax)
            {
                Warn($"{_spec.Name} OCP level must be between 0.001 and {_spec.OcpMax} A.");
                return;
            }

            v = Dp832Driver.Snap(v, _drv.VoltageStep);
            a = Dp832Driver.Snap(a, _drv.CurrentStep);
            ovp = Dp832Driver.Snap(ovp, _drv.VoltageStep);
            ocp = Dp832Driver.Snap(ocp, _drv.CurrentStep);

            if (OvpCheck.IsChecked == true && ovp <= v)
                _log($"! {_spec.Name}: OVP level ({ovp} V) is not above the set voltage ({v} V); it will trip when the output turns on.");
            if (OcpCheck.IsChecked == true && ocp <= a)
                _log($"! {_spec.Name}: OCP level ({ocp} A) is not above the current limit ({a} A); it may trip in CC mode.");

            try
            {
                // While tracking, CH2's voltage follows CH1: sending it here would move CH1 as well.
                if (!_tracked) await _drv.SetVoltageAsync(_spec.Number, v);
                await _drv.SetCurrentAsync(_spec.Number, a);
                await _drv.SetOvpLevelAsync(_spec.Number, ovp);
                await _drv.SetOcpLevelAsync(_spec.Number, ocp);

                // Read back what the supply actually accepted.
                var (rv, ra) = await _drv.GetSetpointsAsync(_spec.Number);
                var prot = await _drv.GetProtectionAsync(_spec.Number);
                ShowSetpoints(rv, ra);
                ShowProtection(prot);
                _log($"{_spec.Name} set to {rv.ToString(_drv.VoltageFormat)} V, {ra.ToString(_drv.CurrentFormat)} A; " +
                     $"OVP {prot.OvpLevel.ToString(_drv.VoltageFormat)} V, OCP {prot.OcpLevel.ToString(_drv.CurrentFormat)} A");
                Applied?.Invoke(_spec.Number);
            }
            catch (Exception ex)
            {
                _log($"! {_spec.Name} apply failed: {ex.Message}");
            }
        }

        // ---------- Protection on/off and clear ----------

        private async void OvpCheck_Click(object sender, RoutedEventArgs e)
        {
            if (_drv == null) return;
            bool on = OvpCheck.IsChecked == true;
            try
            {
                await _drv.SetOvpEnabledAsync(_spec.Number, on);
                _log($"{_spec.Name} OVP {(on ? "enabled" : "disabled")}");
            }
            catch (Exception ex)
            {
                _log($"! {_spec.Name} OVP change failed: {ex.Message}");
                OvpCheck.IsChecked = !on;
            }
            UpdateProtectionKeys();
        }

        private async void OcpCheck_Click(object sender, RoutedEventArgs e)
        {
            if (_drv == null) return;
            bool on = OcpCheck.IsChecked == true;
            try
            {
                await _drv.SetOcpEnabledAsync(_spec.Number, on);
                _log($"{_spec.Name} OCP {(on ? "enabled" : "disabled")}");
            }
            catch (Exception ex)
            {
                _log($"! {_spec.Name} OCP change failed: {ex.Message}");
                OcpCheck.IsChecked = !on;
            }
            UpdateProtectionKeys();
        }

        private async void ClearTrip_Click(object sender, RoutedEventArgs e)
        {
            if (_drv == null) return;
            try
            {
                await _drv.ClearTripsAsync(_spec.Number);
                ShowTrips(false, false);
                _log($"{_spec.Name} protection trip cleared. The output stays off until you turn it on.");
            }
            catch (Exception ex) { _log($"! {_spec.Name} clear failed: {ex.Message}"); }
        }

        // ---------- Output on/off ----------

        private async void Output_Click(object sender, RoutedEventArgs e)
        {
            if (_drv == null) return;
            bool turnOn = !_outputOn;
            if (turnOn && (_ovpTripped || _ocpTripped))
            {
                Warn($"{_spec.Name} has a protection trip. Clear it first, after fixing the cause.");
                SetOutputVisual(_outputOn);
                return;
            }
            try
            {
                await _drv.SetOutputAsync(_spec.Number, turnOn);
                SetOutputVisual(turnOn);
                _log($"{_spec.Name} output {(turnOn ? "ON" : "OFF")}");
            }
            catch (Exception ex)
            {
                _log($"! {_spec.Name} output change failed: {ex.Message}");
                SetOutputVisual(_outputOn);   // put the soft key back as it was
            }
        }

        // ---------- Mouse wheel nudging ----------

        private void SetBox_MouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (_drv == null || sender is not TextBox box) return;
            bool isVolts = box == SetVoltsBox;

            double step = isVolts ? 0.1 : 0.01;
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))   step = isVolts ? _drv.VoltageStep : _drv.CurrentStep;
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) step *= 10;

            double max = isVolts ? MaxVoltage : MaxCurrent;
            double fine = isVolts ? _drv.VoltageStep : _drv.CurrentStep;
            TryReadBox(box, out double value);
            value = Math.Clamp(value + (e.Delta > 0 ? step : -step), 0, max);
            value = Dp832Driver.Snap(value, fine);

            box.Text = value.ToString(isVolts ? _drv.VoltageFormat : _drv.CurrentFormat);
            box.CaretIndex = box.Text.Length;
            e.Handled = true;
        }

        // ---------- Visual helpers ----------

        private void SetBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_loading && sender is TextBox box) box.Background = PendingBrush;   // edited but not applied yet
        }

        /// <summary>The voltage setting last read back from the supply (or applied).</summary>
        public double AppliedVolts { get; private set; }

        private void ShowSetpoints(double v, double a)
        {
            if (_drv == null) return;
            AppliedVolts = v;
            _loading = true;
            SetVoltsBox.Text = v.ToString(_drv.VoltageFormat);
            SetAmpsBox.Text  = a.ToString(_drv.CurrentFormat);
            SetVoltsBox.ClearValue(BackgroundProperty);
            SetAmpsBox.ClearValue(BackgroundProperty);
            _loading = false;
        }

        private void ShowProtection(ProtectionState p)
        {
            if (_drv == null) return;
            _loading = true;
            OvpBox.Text = p.OvpLevel.ToString(_drv.VoltageFormat);
            OcpBox.Text = p.OcpLevel.ToString(_drv.CurrentFormat);
            OvpCheck.IsChecked = p.OvpOn;
            OcpCheck.IsChecked = p.OcpOn;
            UpdateProtectionKeys();
            OvpBox.ClearValue(BackgroundProperty);
            OcpBox.ClearValue(BackgroundProperty);
            _loading = false;
        }

        /// <summary>CV / CC / UR in the header. While the output is off the last mode is shown dimmed, as on the supply.</summary>
        private void SetMode(string mode)
        {
            if (mode != "OFF") _lastMode = mode;
            ModeText.Text = _lastMode;
            ApplyHeaderColours();
        }

        /// <summary>Output on: header lit (inverted) and digits bright. Off: digits dimmed.</summary>
        private void SetOutputVisual(bool on)
        {
            _outputOn = on;
            OutputButton.IsChecked = on;
            OutputButton.Content = on ? "Output On" : "Output Off";
            OnOffText.Text = on ? "On" : "Off";

            string digits = on ? "Bright" : "Dim";
            VoltsText.SetResourceReference(TextBlock.ForegroundProperty, digits);
            AmpsText.SetResourceReference(TextBlock.ForegroundProperty, digits);
            WattsText.SetResourceReference(TextBlock.ForegroundProperty, digits);
            ApplyHeaderColours();
        }

        private void ApplyHeaderColours()
        {
            if (_outputOn)
            {
                // Lit header: channel colour background, black text.
                HeaderBar.SetResourceReference(Border.BackgroundProperty, "Bright");
                HeaderBar.SetResourceReference(TextElement.ForegroundProperty, "Bg");
                ModeText.ClearValue(TextBlock.ForegroundProperty);
            }
            else
            {
                HeaderBar.Background = Brushes.Transparent;
                HeaderBar.SetResourceReference(TextElement.ForegroundProperty, "Bright");
                ModeText.SetResourceReference(TextBlock.ForegroundProperty, "Dim");   // mode is dim while off
            }
        }

        private void UpdateProtectionKeys()
        {
            OvpCheck.Content = OvpCheck.IsChecked == true ? "OVP On" : "OVP Off";
            OcpCheck.Content = OcpCheck.IsChecked == true ? "OCP On" : "OCP Off";
        }

        // Digit formats: two digits before the point on the 30 V channels, one on CH3, like the supply.
        private string VoltsFormat => _spec.MaxVoltage >= 10 ? "00.000" : "0.000";
        private string AmpsFormat => _drv?.Info.HighResolution == true ? "0.0000" : "0.000";

        /// <summary>Shows zeros and sets the unlit "ghost" segments to match the digit count.</summary>
        private void ShowZeros()
        {
            VoltsText.Text = 0.0.ToString(VoltsFormat, CultureInfo.InvariantCulture);
            AmpsText.Text = 0.0.ToString(AmpsFormat, CultureInfo.InvariantCulture);
            WattsText.Text = "00.000";
            VoltsGhost.Text = VoltsText.Text.Replace('0', '8');
            AmpsGhost.Text = AmpsText.Text.Replace('0', '8');
            WattsGhost.Text = "88.888";
        }

        private static bool TryReadBox(TextBox box, out double value) =>
            double.TryParse(box.Text.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out value) ||
            double.TryParse(box.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);

        private void Warn(string message) =>
            MessageBox.Show(Window.GetWindow(this)!, message, _spec.Name, MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}
