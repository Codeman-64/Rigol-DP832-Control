// Rigol DP832 Control - MainWindow.xaml.cs
// Main window: connection, channel panels, graph, logging, limits, console.
// Sequencer / ramp: MainWindow.Automation.cs. Presets / memory / tracking: MainWindow.Presets.cs.
// Battery charger: MainWindow.Charger.cs. Colours / window placement: MainWindow.Appearance.cs.
// The supply's own screen: MainWindow.Display.cs.
// Copyright (C) 2026 T. Carter
// Free software: GNU General Public License v3 or later (GPL-3.0-or-later). See LICENSE.

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Rigol_DP832_Control.Instrument;
using Rigol_DP832_Control.Services;

namespace Rigol_DP832_Control
{
    public partial class MainWindow : Window
    {
        public const string AppVersion = "0.9.3";

        /// <summary>Pause between full read cycles of all three channels, in ms.</summary>
        private const int PollIntervalMs = 100;

        /// <summary>Check OVP/OCP trip status every this many read cycles.</summary>
        private const int TripCheckEvery = 4;

        /// <summary>Most graph points kept per series before the oldest are dropped.</summary>
        private const int MaxGraphPoints = 200_000;

        private readonly AppSettings _settings = AppSettings.Load();
        private readonly ScpiSession _scpi = new();
        private Dp832Info? _info;
        private Dp832Driver? _drv;

        private CancellationTokenSource? _pollCts;
        private Task? _pollTask;
        private readonly bool[] _outputsOn = new bool[3];
        private bool _closeConfirmed;

        // Logging and statistics
        private readonly CsvLogger _csv = new();
        private DateTime _nextLogDue = DateTime.MinValue;
        private readonly ChannelStats[] _stats = { new(), new(), new() };

        // Graph data: one shared time list, and [channel, quantity] value lists (quantity 0=V, 1=A, 2=W)
        private readonly List<double> _gx = new();
        private readonly List<double>[,] _gy = new List<double>[3, 3];
        private DateTime? _graphStart;
        /// <summary>Graph line colours, set from the Appearance tab.</summary>
        private readonly ScottPlot.Color[] ChannelColors =
        {
            new(31, 119, 180),   // CH1 blue
            new(255, 127, 14),   // CH2 orange
            new(44, 160, 44),    // CH3 green
        };

        // Console history
        private readonly List<string> _history = new();
        private int _historyIndex = -1;

        private ChannelPanel[] Panels => new[] { Ch1Panel, Ch2Panel, Ch3Panel };

        public MainWindow()
        {
            InitializeComponent();
            for (int c = 0; c < 3; c++)
                for (int q = 0; q < 3; q++)
                    _gy[c, q] = new List<double>();

            for (int i = 0; i < 3; i++)
            {
                Panels[i].SetChannel(Dp832Driver.Specs[i]);
                Panels[i].SetSoftLimits(_settings.MaxVoltage[i], _settings.MaxCurrent[i]);
            }
            RestoreWindowPlacement();
        }

        // =====================================================================
        // Start-up and shut-down
        // =====================================================================

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            Log($"Rigol DP832 Control {AppVersion}");
            ResourceBox.Text = _settings.LastResource;
            OffOnConnectItem.IsChecked = _settings.OutputsOffOnConnect;
            LogFolderBox.Text = _settings.LogFolder;
            LogIntervalBox.Text = _settings.LogIntervalSeconds.ToString(CultureInfo.CurrentCulture);
            ShowLimitsInBoxes();
            // Each pane gets ONE legend, outside the graph on the right. It must be added only once:
            // every call adds another legend box. It updates itself as lines are added or removed.
            foreach (var wp in GraphPlots) wp.Plot.ShowLegend(ScottPlot.Edge.Right);
            RebuildGraph();
            UpdateStatsText();
            InitAutomation();
            InitPresets();
            InitCharger();
            InitAppearance();
            InitDisplay();
            Scan(includeLan: false);   // USB only: a network scan would disturb instruments other apps are using
        }

        private async void Window_Closing(object? sender, CancelEventArgs e)
        {
            SaveWindowPlacement();
            if (_closeConfirmed || !_scpi.IsOpen)
            {
                _csv.Dispose();
                _scpi.Dispose();
                return;
            }

            // Window is closing while connected: ask about live outputs first.
            e.Cancel = true;
            if (_outputsOn.Any(on => on))
            {
                var answer = MessageBox.Show(this,
                    "One or more outputs are ON.\n\nTurn all outputs off before closing?",
                    "Closing", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
                if (answer == MessageBoxResult.Cancel) return;
                if (answer == MessageBoxResult.Yes)
                {
                    try { await _drv!.SetAllOutputsAsync(false); } catch { /* closing anyway */ }
                }
            }
            await DisconnectAsync();
            _closeConfirmed = true;
            Close();
        }

        // =====================================================================
        // Scan and connect
        // =====================================================================

        private void Scan_Click(object sender, RoutedEventArgs e) => Scan(includeLan: true);

        /// <summary>USB address of this app's model: Rigol USB ID 0x0E11, serial DP8....</summary>
        private static bool IsMyUsb(string r) =>
            r.Contains("0x0E11", StringComparison.OrdinalIgnoreCase) ||
            BenchRegistry.SerialFromResource(r).StartsWith("DP8", StringComparison.OrdinalIgnoreCase);

        private static bool IsMyIdn(string idn) => Dp832Info.Parse(idn, "").IsDp832Family;

        /// <summary>
        /// Lists this app's instruments. At start-up only USB is read, which sends nothing to any
        /// instrument; the network is scanned only when Scan is pressed. Other models, and anything
        /// another bench app has open, are left out so they can't be picked (and disturbed) by mistake.
        /// </summary>
        private async void Scan(bool includeLan)
        {
            string typed = ResourceBox.Text;
            ScanButton.IsEnabled = false;
            StatusText.Text = includeLan ? "Scanning USB and the local network..." : "Scanning USB...";
            var found = new List<string>();
            try
            {
                foreach (var r in ScpiSession.FindInstruments())
                {
                    if (r.StartsWith("USB", StringComparison.OrdinalIgnoreCase) && !IsMyUsb(r)) continue;
                    string? who = BenchRegistry.InUseBy(r);
                    if (who != null) { Log($"  {r} is in use by {who}: not listed."); continue; }
                    found.Add(r);
                }
            }
            catch (Exception ex)
            {
                Log($"! USB scan failed: {ex.Message}");
                Log("  Is NI-VISA installed? Try rebooting after installing it.");
            }
            if (includeLan)
            {
                try
                {
                    foreach (var (r, idn) in await ScpiSession.FindLanInstrumentsAsync())
                    {
                        if (!IsMyIdn(idn)) { Log($"Network: {r} = {idn} (not a DP832 supply: not listed)"); continue; }
                        if (!found.Contains(r)) found.Add(r);
                        Log($"Network: {r} = {idn}");
                    }
                }
                catch (Exception ex)
                {
                    Log($"! Network scan failed: {ex.Message}");
                }
            }
            ScanButton.IsEnabled = !_scpi.IsOpen;
            if (!_scpi.IsOpen) StatusText.Text = "Not connected";

            ResourceBox.Items.Clear();
            foreach (var r in found) ResourceBox.Items.Add(r);
            Log(found.Count > 0
                ? $"Scan: found {found.Count} DP832 supply(s): {string.Join(", ", found)}"
                : includeLan ? "Scan: no DP832 supply found on USB or the local network."
                             : "Scan: no DP832 supply found on USB. Press Scan to search the network too.");

            // Keep the last-used address. Only pick from the list when the box is empty.
            if (typed.Length > 0) ResourceBox.Text = typed;
            else if (found.Count > 0) ResourceBox.SelectedIndex = 0;
        }

        private async void Connect_Click(object sender, RoutedEventArgs e)
        {
            if (_scpi.IsOpen)
            {
                if (_outputsOn.Any(on => on))
                {
                    var answer = MessageBox.Show(this,
                        "One or more outputs are ON.\n\nTurn all outputs off before disconnecting?\n\n" +
                        "Choose No to leave them running.",
                        "Disconnect", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
                    if (answer == MessageBoxResult.Cancel) return;
                    if (answer == MessageBoxResult.Yes)
                    {
                        try
                        {
                            await _drv!.SetAllOutputsAsync(false);
                            Log("All outputs turned off before disconnecting.");
                        }
                        catch (Exception ex) { Log($"! Could not turn outputs off: {ex.Message}"); }
                    }
                    else
                    {
                        Log("Disconnecting with outputs left ON.");
                    }
                }
                await DisconnectAsync();
                return;
            }

            string resource = ResourceBox.Text.Trim();
            if (resource.Length == 0)
            {
                MessageBox.Show(this, "Pick or type an instrument address first.", "Connect",
                                MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            SetBusy(true, "Connecting... (the supply needs about 2 s after a disconnect)");
            try
            {
                _scpi.CommandGapMs = _settings.CommandGapMs;
                await _scpi.OpenAsync(resource);
                // The supply can miss the first question after a reconnect: clear it and ask again, up to 3 tries.
                string idn = "";
                for (int attempt = 1; ; attempt++)
                {
                    try
                    {
                        idn = await _scpi.QueryAsync("*IDN?");
                        break;
                    }
                    catch (Exception ex) when (attempt < 3)
                    {
                        Log($"! *IDN? attempt {attempt} failed ({ex.Message}); clearing the interface and retrying.");
                        await _scpi.ClearAsync();
                        await Task.Delay(500);
                    }
                }
                Log($"> *IDN?\n< {idn}");
                if (!Dp832Info.Parse(idn, "").IsDp832Family)
                    throw new InvalidOperationException(
                        $"That is not a DP832 power supply (it says '{idn}'). Pick the supply's address and try again.");
                // Mark the supply as in use, so the other bench apps leave it alone.
                await _scpi.ClaimAsync(idn, ":SYSTem:COMMunicate:LAN:IPADdress?");

                string opt = "";
                try
                {
                    opt = await _scpi.QueryAsync("*OPT?");
                    Log($"> *OPT?\n< {opt}");
                }
                catch (Exception ex)
                {
                    Log($"! *OPT? not answered ({ex.Message}); assuming no options.");
                }

                _info = Dp832Info.Parse(idn, opt);
                ShowInfo(_info);

                _drv = new Dp832Driver(_scpi, _info);

                if (OffOnConnectItem.IsChecked)
                {
                    await _drv.SetAllOutputsAsync(false);
                    Log("All outputs turned off on connect (File menu setting).");
                }

                foreach (var p in Panels) await p.AttachAsync(_drv, Log);
                // Tracking state is NOT read on connect: the :OUTPut:TRACk? query appears to hang this
                // supply's USB link. The box starts unticked; ticking it sends the setting.
                TrackingCheck.IsChecked = false;

                _settings.LastResource = resource;
                _settings.Save();
                SetConnectedUi(true);
                StatusText.Text = $"Connected  ·  {_info.Model}  ·  {Describe(resource)}";

                foreach (var s in _stats) s.Reset();
                UpdateStatsText();

                _pollCts = new CancellationTokenSource();
                _pollTask = PollLoopAsync(_pollCts.Token);
            }
            catch (Exception ex)
            {
                foreach (var p in Panels) p.Detach();
                _drv = null;
                _scpi.Close();
                Log($"! Connect failed: {ex.Message}");
                StatusText.Text = "Not connected";
                MessageBox.Show(this, $"Could not connect to\n{resource}\n\n{ex.Message}", "Connect",
                                MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                SetBusy(false);
            }
        }

        private async Task DisconnectAsync(string reason = "Disconnected.")
        {
            await StopRunAndWaitAsync("Disconnecting.");
            _pollCts?.Cancel();
            if (_pollTask != null)
            {
                try { await _pollTask; } catch { /* already reported */ }
            }
            _pollTask = null;
            _pollCts = null;

            if (_csv.IsRunning) StopLogging();

            foreach (var p in Panels) p.Detach();
            Array.Clear(_outputsOn);
            _drv = null;
            _scpi.Close();
            _info = null;
            ShowInfo(null);
            SetConnectedUi(false);
            StatusText.Text = "Not connected";
            RateText.Text = "";
            Log($"{reason} Front panel returned to local control.");
        }

        // =====================================================================
        // Live readings
        // =====================================================================

        private async Task PollLoopAsync(CancellationToken ct)
        {
            int failures = 0;
            long cycle = 0;
            var sw = Stopwatch.StartNew();

            while (!ct.IsCancellationRequested)
            {
                try
                {
                    var readings = new ChannelReading[3];
                    for (int i = 0; i < 3; i++)
                    {
                        readings[i] = await _drv!.ReadChannelAsync(i + 1);
                        if (ct.IsCancellationRequested) return;
                        _outputsOn[i] = readings[i].OutputOn;
                        Panels[i].ShowReading(readings[i]);
                    }

                    if (cycle % TripCheckEvery == 0)
                    {
                        for (int i = 0; i < 3; i++)
                        {
                            var (ovp, ocp) = await _drv!.GetTripsAsync(i + 1);
                            if (ct.IsCancellationRequested) return;
                            if (Panels[i].ShowTrips(ovp, ocp))
                                Log($"! CH{i + 1} {(ovp ? "OVP" : "")}{(ovp && ocp ? " + " : "")}{(ocp ? "OCP" : "")} TRIPPED - output turned off by the supply.");
                        }
                    }

                    OnSample(readings, DateTime.Now);

                    cycle++;
                    failures = 0;
                    RateText.Text = $"Update every {sw.Elapsed.TotalSeconds:0.00} s";
                    sw.Restart();
                }
                catch (Exception ex)
                {
                    if (ct.IsCancellationRequested) return;
                    failures++;
                    Log($"! Read failed ({failures}/3): {ex.Message}");
                    if (failures >= 3)
                    {
                        _ = Dispatcher.InvokeAsync(async () =>
                        {
                            await DisconnectAsync("Link lost after 3 failed reads.");
                            MessageBox.Show(this,
                                "The connection to the supply was lost.\n\n" +
                                "Its outputs keep their last settings. Check the cable, then reconnect.",
                                "Link lost", MessageBoxButton.OK, MessageBoxImage.Warning);
                        });
                        return;
                    }
                }

                try { await Task.Delay(PollIntervalMs, ct); }
                catch (TaskCanceledException) { return; }
            }
        }

        /// <summary>Called once per full read of all three channels.</summary>
        private void OnSample(ChannelReading[] readings, DateTime now)
        {
            // Latest readings for the charger.
            _latest = readings;
            _latestTime = now;

            // Statistics
            for (int i = 0; i < 3; i++) _stats[i].Add(readings[i], now);
            UpdateStatsText();

            // CSV log
            if (_csv.IsRunning && now >= _nextLogDue)
            {
                try
                {
                    // Rows are scheduled on a fixed grid, so a 1 s interval averages exactly 1 s.
                    var step = TimeSpan.FromSeconds(_settings.LogIntervalSeconds);
                    _nextLogDue = _nextLogDue == DateTime.MinValue ? now + step : _nextLogDue + step;
                    if (_nextLogDue < now) _nextLogDue = now + step;   // catch up after a pause
                    _csv.Write(now, readings);
                    LogFileText.Text = $"{Path.GetFileName(_csv.FilePath)}  ·  {_csv.Rows} rows";
                }
                catch (Exception ex)
                {
                    Log($"! Writing the log failed: {ex.Message}");
                    StopLogging();
                }
            }

            // Graph
            _graphStart ??= now;
            _gx.Add((now - _graphStart.Value).TotalSeconds);
            for (int c = 0; c < 3; c++)
            {
                _gy[c, 0].Add(readings[c].Volts);
                _gy[c, 1].Add(readings[c].Amps);
                _gy[c, 2].Add(readings[c].Watts);
            }
            if (_gx.Count > MaxGraphPoints)
            {
                int drop = MaxGraphPoints / 10;
                _gx.RemoveRange(0, drop);
                foreach (var list in _gy) list.RemoveRange(0, drop);
            }
            UpdateGraphView();
        }

        // =====================================================================
        // Graph
        // =====================================================================

        private static readonly string[] QuantityNames = { "V", "A", "W" };
        private static readonly string[] AxisLabels = { "Voltage (V)", "Current (A)", "Power (W)" };

        /// <summary>One graph pane per quantity: volts, amps, watts (stacked, same time axis).</summary>
        private ScottPlot.WPF.WpfPlot[] GraphPlots => new[] { PlotV, PlotA, PlotW };
        private RowDefinition[] GraphRows => new[] { RowV, RowA, RowW };

        private bool[] VisibleQuantities => new[]
        {
            ShowV.IsChecked == true, ShowA.IsChecked == true, ShowW.IsChecked == true
        };

        private bool[] VisibleChannels => new[]
        {
            GraphCh1.IsChecked == true, GraphCh2.IsChecked == true, GraphCh3.IsChecked == true
        };

        /// <summary>Window width in seconds; 0 = show everything.</summary>
        private double WindowSeconds => WindowBox.SelectedIndex switch
        {
            0 => 30, 1 => 60, 2 => 300, 3 => 900, 4 => 3600, _ => 0
        };

        private void GraphSetting_Changed(object sender, RoutedEventArgs e)
        {
            if (IsLoaded) RebuildGraph();
        }

        private void GraphCombo_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (IsLoaded) RebuildGraph();
        }

        /// <summary>
        /// Rebuilds the stacked graphs: one pane per ticked quantity, one coloured line per ticked channel.
        /// Only the bottom pane shows the time label.
        /// </summary>
        private void RebuildGraph()
        {
            var q = VisibleQuantities;
            var ch = VisibleChannels;
            int bottom = Array.LastIndexOf(q, true);

            for (int k = 0; k < 3; k++)
            {
                var wp = GraphPlots[k];
                GraphRows[k].Height = q[k] ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
                wp.Visibility = q[k] ? Visibility.Visible : Visibility.Collapsed;

                var plot = wp.Plot;
                plot.Clear();
                if (!q[k]) continue;

                for (int c = 0; c < 3; c++)
                {
                    if (!ch[c]) continue;
                    var line = plot.Add.Scatter(_gx, _gy[c, k]);
                    line.LegendText = $"CH{c + 1}";
                    line.Color = ChannelColors[c];
                    line.LineWidth = 2;
                    line.MarkerSize = 0;
                }

                plot.YLabel(AxisLabels[k]);
                plot.XLabel(k == bottom ? "Time (s)" : "");
                plot.Axes.Left.MinimumSize = 70;   // keeps the panes lined up left to right
            }
            UpdateGraphView();
        }

        private void UpdateGraphView()
        {
            var q = VisibleQuantities;
            if (PauseButton.IsChecked == true || _gx.Count == 0)
            {
                for (int k = 0; k < 3; k++) if (q[k]) GraphPlots[k].Refresh();
                return;
            }

            double tNow = _gx[^1];
            double w = WindowSeconds;
            double xMin = w > 0 ? Math.Max(_gx[0], tNow - w) : _gx[0];
            double xMax = w > 0 ? xMin + w : Math.Max(tNow, xMin + 1);

            var ch = VisibleChannels;
            for (int k = 0; k < 3; k++)
            {
                if (!q[k]) continue;

                // Fit the Y axis to the highest value shown in the window.
                double yMax = 0;
                for (int c = 0; c < 3; c++)
                {
                    if (!ch[c]) continue;
                    var ys = _gy[c, k];
                    for (int i = _gx.Count - 1; i >= 0 && _gx[i] >= xMin; i--)
                        yMax = Math.Max(yMax, ys[i]);
                }
                if (yMax <= 0) yMax = k == 0 ? 1 : 0.1;

                var plot = GraphPlots[k].Plot;
                plot.Axes.SetLimits(xMin, xMax, 0, yMax * 1.1);
                GraphPlots[k].Refresh();
            }
        }

        private void ClearGraph_Click(object sender, RoutedEventArgs e)
        {
            _gx.Clear();
            foreach (var list in _gy) list.Clear();
            _graphStart = null;
            RebuildGraph();
        }

        private void SavePng_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "PNG image (*.png)|*.png",
                FileName = $"DP832_graph_{DateTime.Now:yyyyMMdd_HHmmss}.png",
                InitialDirectory = _settings.LogFolder
            };
            if (dlg.ShowDialog(this) != true) return;

            string folder = Path.GetDirectoryName(dlg.FileName) ?? "";
            string stem = Path.GetFileNameWithoutExtension(dlg.FileName);
            var q = VisibleQuantities;
            try
            {
                for (int k = 0; k < 3; k++)
                {
                    if (!q[k]) continue;
                    string file = Path.Combine(folder, $"{stem}_{QuantityNames[k]}.png");
                    var plot = GraphPlots[k].Plot;
                    plot.XLabel("Time (s)");   // every saved picture gets the time label
                    plot.SavePng(file, 1600, 600);
                    Log($"Graph saved: {file}");
                }
                RebuildGraph();   // put the on-screen labels back
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "Save PNG", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        // =====================================================================
        // Logging and statistics
        // =====================================================================

        private void LogButton_Click(object sender, RoutedEventArgs e)
        {
            if (_csv.IsRunning)
            {
                StopLogging();
                return;
            }

            if (!double.TryParse(LogIntervalBox.Text.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out double interval)
                || interval < 0 || interval > 3600)
            {
                MessageBox.Show(this, "Interval must be between 0 and 3600 seconds.", "Logging",
                                MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            _settings.LogIntervalSeconds = interval;
            _settings.Save();

            try
            {
                _csv.Start(_settings.LogFolder, _info?.Model ?? "", _info?.Serial ?? "");
                _nextLogDue = DateTime.MinValue;
                LogButton.Content = "Stop logging";
                LogIntervalBox.IsEnabled = false;
                LogFileText.Text = $"{Path.GetFileName(_csv.FilePath)}  ·  0 rows";
                LogStatusText.Text = "Logging: ON";
                Log($"Logging started: {_csv.FilePath}");
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"Could not start the log file.\n\n{ex.Message}", "Logging",
                                MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void StopLogging()
        {
            _csv.Stop();
            LogButton.Content = "Start logging";
            LogIntervalBox.IsEnabled = true;
            LogStatusText.Text = "Logging: off";
            Log($"Logging stopped: {_csv.Rows} rows in {_csv.FilePath}");
            LogFileText.Text = $"Last file: {Path.GetFileName(_csv.FilePath)} ({_csv.Rows} rows)";
        }

        private void BrowseLogFolder_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog
            {
                Title = "Choose the folder for log files",
                InitialDirectory = Directory.Exists(_settings.LogFolder) ? _settings.LogFolder : ""
            };
            if (dlg.ShowDialog(this) != true) return;
            _settings.LogFolder = dlg.FolderName;
            _settings.Save();
            LogFolderBox.Text = dlg.FolderName;
        }

        private void OpenLogFolder_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Directory.CreateDirectory(_settings.LogFolder);
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_settings.LogFolder}\"") { UseShellExecute = true });
            }
            catch (Exception ex) { Log($"! Could not open the folder: {ex.Message}"); }
        }

        private void ResetStats_Click(object sender, RoutedEventArgs e)
        {
            foreach (var s in _stats) s.Reset();
            UpdateStatsText();
            Log("Statistics reset.");
        }

        private void UpdateStatsText()
        {
            string Row(string label, Func<ChannelStats, string> value) =>
                $"{label,-16}{value(_stats[0]),14}{value(_stats[1]),14}{value(_stats[2]),14}\n";

            var sb = new StringBuilder();
            sb.Append($"{"",-16}{"CH1",14}{"CH2",14}{"CH3",14}\n");
            sb.Append(Row("Voltage min",  s => s.Count == 0 ? "-" : $"{s.MinV:0.000} V"));
            sb.Append(Row("Voltage avg",  s => s.Count == 0 ? "-" : $"{s.AvgV:0.000} V"));
            sb.Append(Row("Voltage max",  s => s.Count == 0 ? "-" : $"{s.MaxV:0.000} V"));
            sb.Append(Row("Current min",  s => s.Count == 0 ? "-" : $"{s.MinA:0.0000} A"));
            sb.Append(Row("Current avg",  s => s.Count == 0 ? "-" : $"{s.AvgA:0.0000} A"));
            sb.Append(Row("Current max",  s => s.Count == 0 ? "-" : $"{s.MaxA:0.0000} A"));
            sb.Append(Row("Power min",    s => s.Count == 0 ? "-" : $"{s.MinW:0.000} W"));
            sb.Append(Row("Power avg",    s => s.Count == 0 ? "-" : $"{s.AvgW:0.000} W"));
            sb.Append(Row("Power max",    s => s.Count == 0 ? "-" : $"{s.MaxW:0.000} W"));
            sb.Append('\n');
            sb.Append(Row("Energy",       s => $"{s.WattHours:0.0000} Wh"));
            sb.Append(Row("Charge",       s => $"{s.AmpHours * 1000:0.00} mAh"));
            sb.Append(Row("Readings",     s => s.Count.ToString()));
            StatsBox.Text = sb.ToString();
        }

        // =====================================================================
        // Software limits
        // =====================================================================

        private void ShowLimitsInBoxes()
        {
            MaxV1Box.Text = _settings.MaxVoltage[0].ToString("0.###");
            MaxV2Box.Text = _settings.MaxVoltage[1].ToString("0.###");
            MaxV3Box.Text = _settings.MaxVoltage[2].ToString("0.###");
            MaxA1Box.Text = _settings.MaxCurrent[0].ToString("0.####");
            MaxA2Box.Text = _settings.MaxCurrent[1].ToString("0.####");
            MaxA3Box.Text = _settings.MaxCurrent[2].ToString("0.####");
        }

        private void SaveLimits_Click(object sender, RoutedEventArgs e)
        {
            var vBoxes = new[] { MaxV1Box, MaxV2Box, MaxV3Box };
            var aBoxes = new[] { MaxA1Box, MaxA2Box, MaxA3Box };
            var newV = new double[3];
            var newA = new double[3];

            for (int i = 0; i < 3; i++)
            {
                var spec = Dp832Driver.Specs[i];
                if (!double.TryParse(vBoxes[i].Text.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out newV[i])
                    || newV[i] <= 0 || newV[i] > spec.MaxVoltage)
                {
                    MessageBox.Show(this, $"{spec.Name} max volts must be above 0 and no more than {spec.MaxVoltage} V.",
                                    "Limits", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                if (!double.TryParse(aBoxes[i].Text.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out newA[i])
                    || newA[i] <= 0 || newA[i] > spec.MaxCurrent)
                {
                    MessageBox.Show(this, $"{spec.Name} max amps must be above 0 and no more than {spec.MaxCurrent} A.",
                                    "Limits", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
            }

            _settings.MaxVoltage = newV;
            _settings.MaxCurrent = newA;
            _settings.Save();
            for (int i = 0; i < 3; i++) Panels[i].SetSoftLimits(newV[i], newA[i]);
            Log("Software limits saved.");
        }

        private void ResetLimits_Click(object sender, RoutedEventArgs e)
        {
            _settings.MaxVoltage = Dp832Driver.Specs.Select(s => s.MaxVoltage).ToArray();
            _settings.MaxCurrent = Dp832Driver.Specs.Select(s => s.MaxCurrent).ToArray();
            _settings.Save();
            ShowLimitsInBoxes();
            for (int i = 0; i < 3; i++) Panels[i].SetSoftLimits(_settings.MaxVoltage[i], _settings.MaxCurrent[i]);
            Log("Software limits reset to the full range.");
        }

        // =====================================================================
        // All On / All Off / STOP
        // =====================================================================

        private async void AllOn_Click(object sender, RoutedEventArgs e)
        {
            if (_drv == null) return;
            var answer = MessageBox.Show(this, "Turn ON all three outputs?", "All On",
                                         MessageBoxButton.OKCancel, MessageBoxImage.Question);
            if (answer != MessageBoxResult.OK) return;
            try
            {
                await _drv.SetAllOutputsAsync(true);
                Log("All outputs ON");
            }
            catch (Exception ex) { Log($"! All On failed: {ex.Message}"); }
        }

        private async void AllOff_Click(object sender, RoutedEventArgs e) => await AllOffAsync("All outputs OFF");

        private async void Stop_Click(object sender, RoutedEventArgs e) => await AllOffAsync("STOP: all outputs OFF");

        private async void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape && _drv != null)
            {
                e.Handled = true;
                await AllOffAsync("STOP (Esc): all outputs OFF");
            }
        }

        private async Task AllOffAsync(string message)
        {
            if (_drv == null) return;
            StopRun("STOP / All Off pressed.");
            try
            {
                await _drv.SetAllOutputsAsync(false);
                Log(message);
            }
            catch (Exception ex)
            {
                Log($"! Turning outputs off FAILED: {ex.Message}");
                MessageBox.Show(this, "Could not turn the outputs off.\nUse the supply's front panel.",
                                "STOP failed", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        // =====================================================================
        // SCPI console
        // =====================================================================

        private void Send_Click(object sender, RoutedEventArgs e) => SendCommand();

        private void CommandBox_KeyDown(object sender, KeyEventArgs e)
        {
            switch (e.Key)
            {
                case Key.Enter:
                    SendCommand();
                    e.Handled = true;
                    break;
                case Key.Up when _history.Count > 0:
                    _historyIndex = Math.Max(0, _historyIndex - 1);
                    CommandBox.Text = _history[_historyIndex];
                    CommandBox.CaretIndex = CommandBox.Text.Length;
                    e.Handled = true;
                    break;
                case Key.Down when _history.Count > 0:
                    _historyIndex = Math.Min(_history.Count, _historyIndex + 1);
                    CommandBox.Text = _historyIndex < _history.Count ? _history[_historyIndex] : "";
                    CommandBox.CaretIndex = CommandBox.Text.Length;
                    e.Handled = true;
                    break;
            }
        }

        private async void SendCommand()
        {
            string cmd = CommandBox.Text.Trim();
            if (cmd.Length == 0 || !_scpi.IsOpen) return;

            if (_history.Count == 0 || _history[^1] != cmd) _history.Add(cmd);
            _historyIndex = _history.Count;
            CommandBox.Clear();

            try
            {
                if (cmd.Contains('?'))
                {
                    string reply = await _scpi.QueryAsync(cmd);
                    Log($"> {cmd}\n< {reply}");
                }
                else
                {
                    await _scpi.WriteAsync(cmd);
                    Log($"> {cmd}");
                }

                foreach (var err in await _scpi.DrainErrorsAsync())
                    Log($"! Supply error: {err}");
            }
            catch (Exception ex)
            {
                Log($"! {ex.Message}");
            }
            finally
            {
                CommandBox.Focus();
            }
        }

        private void ClearLog_Click(object sender, RoutedEventArgs e) => LogBox.Clear();

        // =====================================================================
        // Menu
        // =====================================================================

        private void OffOnConnect_Click(object sender, RoutedEventArgs e)
        {
            _settings.OutputsOffOnConnect = OffOnConnectItem.IsChecked;
            _settings.Save();
        }

        private void Exit_Click(object sender, RoutedEventArgs e) => Close();

        private void About_Click(object sender, RoutedEventArgs e)
        {
            string connection = _scpi.IsOpen ? $"{Describe(_scpi.ResourceName)} ({_scpi.ResourceName})" : "";
            new AboutWindow(_info, connection) { Owner = this }.ShowDialog();
        }

        // =====================================================================
        // Helpers
        // =====================================================================

        private void ShowInfo(Dp832Info? info)
        {
            ModelText.Text = info?.Model ?? "-";
            SerialText.Text = info?.Serial ?? "-";
            FirmwareText.Text = info?.Firmware ?? "-";
            ResolutionText.Text = info?.ResolutionText ?? "-";
            OptionsText.Text = info == null ? "-"
                             : info.Options.Count == 0 ? "(none reported)"
                             : string.Join(", ", info.Options);
        }

        private void SetConnectedUi(bool connected)
        {
            ConnectButton.Content = connected ? "Disconnect" : "Connect";
            CommandBox.IsEnabled = SendButton.IsEnabled = connected;
            AllOnButton.IsEnabled = AllOffButton.IsEnabled = StopButton.IsEnabled = connected;
            LogButton.IsEnabled = connected;
            ResourceBox.IsEnabled = ScanButton.IsEnabled = !connected;
            SetRunUi(IsRunActive);
            SetPresetUi(connected);
            SetDisplayUi(connected);
        }

        private void Log(string text)
        {
            LogBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {text.Replace("\n", "\n           ")}\n");
            LogBox.ScrollToEnd();
        }

        private void SetBusy(bool busy, string? status = null)
        {
            Mouse.OverrideCursor = busy ? Cursors.Wait : null;
            ConnectButton.IsEnabled = !busy;
            if (status != null) StatusText.Text = status;
        }

        private static string Describe(string resource) =>
            resource.StartsWith("USB", StringComparison.OrdinalIgnoreCase) ? "USB"
            : resource.StartsWith("TCPIP", StringComparison.OrdinalIgnoreCase) ? "LAN"
            : resource;
    }
}
