// Rigol DP832 Control - MainWindow.Appearance.cs
// Channel colours (configurable) and remembering the window's size, position and tab.
// Copyright (C) 2026 T. Carter
// Free software: GNU General Public License v3 or later (GPL-3.0-or-later). See LICENSE.

using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Rigol_DP832_Control.Services;

namespace Rigol_DP832_Control
{
    public partial class MainWindow
    {
        /// <summary>
        /// Colours offered in the Appearance lists (bright ones, to read well on the black screen).
        /// The first is the DP832's own green. Any other name or #RRGGBB can be typed.
        /// </summary>
        private static readonly string[] PresetColors =
        {
            "#3CFF73", "#FFC940", "#4FC3F7",
            "Lime", "Chartreuse", "SpringGreen", "Gold", "Yellow", "Orange", "Tomato", "Red",
            "HotPink", "Violet", "Cyan", "DeepSkyBlue", "DodgerBlue", "White", "Silver"
        };

        private ComboBox[] ColorBoxes => new[] { Color1Box, Color2Box, Color3Box };
        private Border[] Swatches => new[] { Swatch1, Swatch2, Swatch3 };

        /// <summary>Called once from Window_Loaded.</summary>
        private void InitAppearance()
        {
            foreach (var box in ColorBoxes)
                foreach (var c in PresetColors) box.Items.Add(c);
            ShowColorsInBoxes();
            ApplyChannelColors();

            int tab = _settings.LastTab;
            if (tab >= 0 && tab < MainTabs.Items.Count) MainTabs.SelectedIndex = tab;
        }

        // =====================================================================
        // Channel colours
        // =====================================================================

        private static bool TryParseColor(string text, out Color color)
        {
            try
            {
                if (ColorConverter.ConvertFromString(text.Trim()) is Color c)
                {
                    color = c;
                    return true;
                }
            }
            catch { /* not a colour */ }
            color = Colors.Gray;
            return false;
        }

        private void ShowColorsInBoxes()
        {
            for (int i = 0; i < 3; i++) ColorBoxes[i].Text = _settings.ChannelColors[i];
            UpdateSwatches();
        }

        private void ColorBox_Changed(object sender, TextChangedEventArgs e)
        {
            if (IsLoaded) UpdateSwatches();
        }

        private void UpdateSwatches()
        {
            for (int i = 0; i < 3; i++)
                Swatches[i].Background = TryParseColor(ColorBoxes[i].Text, out var c)
                    ? new SolidColorBrush(c)
                    : Brushes.Transparent;
        }

        /// <summary>Applies the saved colours to the panels and the graph.</summary>
        private void ApplyChannelColors()
        {
            for (int i = 0; i < 3; i++)
            {
                if (!TryParseColor(_settings.ChannelColors[i], out var c))
                    TryParseColor(AppSettings.DefaultChannelColors[i], out c);
                Panels[i].SetAccent(c);
                ChannelColors[i] = new ScottPlot.Color(c.R, c.G, c.B);
            }
            RebuildGraph();
        }

        private void ApplyColors_Click(object sender, RoutedEventArgs e)
        {
            var names = new string[3];
            for (int i = 0; i < 3; i++)
            {
                names[i] = ColorBoxes[i].Text.Trim();
                if (!TryParseColor(names[i], out _))
                {
                    Warn($"CH{i + 1}: \"{names[i]}\" is not a colour. Use a name like Gold, or a hex value like #FFD700.");
                    return;
                }
            }
            _settings.ChannelColors = names;
            _settings.Save();
            ApplyChannelColors();
            Log("Channel colours saved.");
        }

        private void ResetColors_Click(object sender, RoutedEventArgs e)
        {
            _settings.ChannelColors = AppSettings.DefaultChannelColors.ToArray();
            _settings.Save();
            ShowColorsInBoxes();
            ApplyChannelColors();
            Log("Channel colours reset to defaults.");
        }

        // =====================================================================
        // Window size, position and tab
        // =====================================================================

        /// <summary>Called from the constructor, before the window is shown.</summary>
        private void RestoreWindowPlacement()
        {
            if (_settings.WindowWidth is double w && _settings.WindowHeight is double h &&
                _settings.WindowLeft is double left && _settings.WindowTop is double top)
            {
                // Only restore if at least part of the title bar would be on a screen
                // (a monitor may have been unplugged since last time).
                var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                                      SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
                var titleBar = new Rect(left, top, w, 40);
                if (screen.IntersectsWith(titleBar) && w >= MinWidth && h >= MinHeight)
                {
                    WindowStartupLocation = WindowStartupLocation.Manual;
                    Left = left;
                    Top = top;
                    Width = w;
                    Height = h;
                }
            }
            if (_settings.WindowMaximized) WindowState = WindowState.Maximized;
        }

        /// <summary>Called when the window closes.</summary>
        private void SaveWindowPlacement()
        {
            // When maximised, keep the normal size underneath so un-maximising next time looks right.
            var r = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
            _settings.WindowLeft = r.Left;
            _settings.WindowTop = r.Top;
            _settings.WindowWidth = r.Width;
            _settings.WindowHeight = r.Height;
            _settings.WindowMaximized = WindowState == WindowState.Maximized;
            _settings.LastTab = MainTabs.SelectedIndex;
            _settings.Save();
        }
    }
}
