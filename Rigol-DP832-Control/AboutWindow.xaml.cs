// Rigol DP832 Control - AboutWindow.xaml.cs
// Version, author, connected instrument, system details and credits.
// Copyright (C) 2026 T. Carter
// Free software: GNU General Public License v3 or later (GPL-3.0-or-later). See LICENSE.

using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Navigation;
using Rigol_DP832_Control.Instrument;

namespace Rigol_DP832_Control
{
    public partial class AboutWindow : Window
    {
        private readonly string _details;

        public AboutWindow(Dp832Info? info, string connection)
        {
            InitializeComponent();

            VersionText.Text = $"Version {MainWindow.AppVersion}";

            InstrumentText.Text = info == null
                ? "Not connected"
                : $"{info.Manufacturer} {info.Model}\n" +
                  $"Serial {info.Serial}, firmware {info.Firmware}\n" +
                  $"Options: {(info.Options.Count == 0 ? "none reported" : string.Join(", ", info.Options))}\n" +
                  $"Resolution: {info.ResolutionText}\n" +
                  $"Connection: {connection}";

            SystemText.Text =
                $"{RuntimeInformation.OSDescription.Trim()} ({RuntimeInformation.OSArchitecture})\n" +
                $"{RuntimeInformation.FrameworkDescription}";

            var sb = new StringBuilder();
            sb.AppendLine($"Rigol DP832 Control {VersionText.Text}");
            sb.AppendLine("Instrument:");
            sb.AppendLine(InstrumentText.Text);
            sb.AppendLine("System:");
            sb.AppendLine(SystemText.Text);
            _details = sb.ToString();
        }

        private void Link_RequestNavigate(object sender, RequestNavigateEventArgs e)
        {
            try { Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true }); }
            catch { /* no browser or mail program set up */ }
            e.Handled = true;
        }

        private void Copy_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Clipboard.SetText(_details);
                MessageBox.Show(this, "Details copied to the clipboard.", "About", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch { /* clipboard busy */ }
        }

        private void Close_Click(object sender, RoutedEventArgs e) => Close();
    }
}
