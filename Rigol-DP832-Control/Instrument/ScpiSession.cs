// Rigol DP832 Control - ScpiSession.cs
// Thin wrapper around a VISA message-based session (USB or LAN).
// Copyright (C) 2026 T. Carter
// Free software: GNU General Public License v3 or later (GPL-3.0-or-later). See LICENSE.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Ivi.Visa;

namespace Rigol_DP832_Control.Instrument
{
    public sealed class ScpiSession : IDisposable
    {
        private IMessageBasedSession? _session;
        private readonly SemaphoreSlim _lock = new(1, 1);
        private DateTime _lastIo = DateTime.MinValue;
        private static DateTime _lastClosed = DateTime.MinValue;

        /// <summary>Minimum wait between closing and reopening a connection, in ms.</summary>
        public const int ReconnectSettleMs = 2000;

        /// <summary>Gap after a setting (write) on a network connection, in ms.</summary>
        public const int LanCommandGapMs = 100;

        private int _afterWriteGapMs = 25;
        private bool _lastWasWrite;

        private bool IsSocket => ResourceName.EndsWith("SOCKET", StringComparison.OrdinalIgnoreCase);

        /// <summary>Minimum gap between commands, in ms. The DP832 can drop commands sent too quickly.</summary>
        public int CommandGapMs { get; set; } = 50;

        /// <summary>How long to wait for a reply, in ms.</summary>
        public int TimeoutMs { get; set; } = 2000;

        public bool IsOpen => _session != null;
        public string ResourceName { get; private set; } = "";

        /// <summary>Lists USB and LAN instruments that VISA can see.</summary>
        public static List<string> FindInstruments()
        {
            var found = new List<string>();
            foreach (var pattern in new[] { "USB?*INSTR", "TCPIP?*INSTR" })
            {
                try { found.AddRange(GlobalResourceManager.Find(pattern)); }
                catch (Exception) { /* nothing found on this bus - not an error */ }
            }
            return found.Distinct().ToList();
        }

        /// <summary>
        /// Finds instruments on the local network. VISA itself only lists network instruments
        /// that were added by hand, so this checks every address in this PC's subnet(s) for an
        /// open LXI / VXI-11 port (111), skipping instruments other bench apps are using, then confirms each candidate
        /// by asking *IDN? over VISA. Returns resource strings with the instrument's reply.
        /// </summary>
        public static async Task<List<(string Resource, string Idn)>> FindLanInstrumentsAsync(int timeoutMs = 400)
        {
            var targets = new HashSet<IPAddress>();
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up ||
                    ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    byte[] b = ua.Address.GetAddressBytes();
                    if (b[0] == 169 && b[1] == 254) continue;          // no DHCP address on this adapter
                    for (int host = 1; host <= 254; host++)            // scan the /24 this PC is on
                    {
                        if (host == b[3]) continue;
                        targets.Add(new IPAddress(new[] { b[0], b[1], b[2], (byte)host }));
                    }
                }
            }

            // Leave alone any instrument another bench app is connected to.
            var busy = BenchRegistry.BusyIps();
            targets.RemoveWhere(ip => busy.Contains(ip.ToString()));

            // Step 1: which addresses have port 111 open?
            var candidates = new List<IPAddress>();
            var portChecks = targets.Select(async ip =>
            {
                foreach (int port in new[] { 111 })   // portmapper only: never open 5555 here, it can knock a live connection off
                {
                    using var client = new TcpClient();
                    try
                    {
                        var connect = client.ConnectAsync(ip, port);
                        if (await Task.WhenAny(connect, Task.Delay(timeoutMs)) == connect && client.Connected)
                        {
                            lock (candidates) candidates.Add(ip);
                            return;
                        }
                    }
                    catch { /* nothing there */ }
                }
            });
            await Task.WhenAll(portChecks);

            // Step 2: confirm each candidate is an instrument by asking *IDN? through VISA.
            var found = new List<(string, string)>();
            var idnChecks = candidates.Select(ip => Task.Run(() =>
            {
                // Identify over VXI-11 only (separate link per client); never the raw socket.
                string? idn = TryIdn($"TCPIP0::{ip}::INSTR");
                if (idn != null) lock (found) found.Add(($"TCPIP0::{ip}::INSTR", idn));
            }));
            await Task.WhenAll(idnChecks);
            return found.OrderBy(f => f.Item1).ToList();
        }

        /// <summary>Opens a resource briefly and asks *IDN?. Returns null if nothing sensible answers.</summary>
        private static string? TryIdn(string resource)
        {
            try
            {
                using var s = GlobalResourceManager.Open(resource, AccessModes.None, 2000) as IMessageBasedSession;
                if (s == null) return null;
                s.TimeoutMilliseconds = 1500;
                s.TerminationCharacter = (byte)'\n';
                s.TerminationCharacterEnabled = true;
                s.RawIO.Write("*IDN?\n");
                string idn = s.RawIO.ReadString().Trim();
                return idn.Length > 0 ? idn : null;
            }
            catch { return null; }
        }

        /// <summary>Opens a session to the given VISA resource string.</summary>
        public Task OpenAsync(string resource) => Task.Run(() =>
        {
            Close();
            // Never touch an instrument another bench app has open: even one stray question mixes up its replies.
            string? who = BenchRegistry.InUseBy(resource);
            if (who != null)
                throw new InvalidOperationException($"{resource} is already in use by {who}. Disconnect it there first.");

            // The supply needs a moment after a disconnect before it answers over USB again.
            double sinceClose = (DateTime.Now - _lastClosed).TotalMilliseconds;
            if (sinceClose < ReconnectSettleMs) Thread.Sleep((int)(ReconnectSettleMs - sinceClose));

            // Over the network the DP832 drops commands sent too soon after a setting (a write with no reply).
            // Queries are paced by waiting for the answer, so they keep the normal gap.
            _afterWriteGapMs = resource.StartsWith("TCPIP", StringComparison.OrdinalIgnoreCase)
                ? Math.Max(CommandGapMs, LanCommandGapMs)
                : CommandGapMs;

            var s = GlobalResourceManager.Open(resource) as IMessageBasedSession
                    ?? throw new InvalidOperationException("That resource is not a message-based instrument.");
            s.TimeoutMilliseconds = TimeoutMs;
            s.TerminationCharacter = (byte)'\n';
            s.TerminationCharacterEnabled = true;
            try { s.Clear(); } catch { /* not supported on raw sockets */ }
            Thread.Sleep(300);   // let the device clear finish before the first command
            _session = s;
            ResourceName = resource;
            _lastIo = DateTime.Now;
        });

        /// <summary>
        /// Call once the instrument has answered *IDN?. Records it as in use by this app, so the other
        /// bench apps leave it alone, and fails if another app already has the same instrument by the
        /// other route (for example it is on LAN there and on USB here). Over USB the instrument's own
        /// IP address is asked with ipQuery, so a network scan in another app can skip it too.
        /// </summary>
        public async Task ClaimAsync(string idn, string ipQuery)
        {
            string serial = BenchRegistry.SerialFromIdn(idn);
            if (serial.Length == 0) serial = BenchRegistry.SerialFromResource(ResourceName);
            string ip = BenchRegistry.HostFromResource(ResourceName);
            if (ip.Length == 0)
            {
                try
                {
                    string r = (await QueryAsync(ipQuery).ConfigureAwait(false)).Trim().Trim('"');
                    if (IPAddress.TryParse(r, out var a) && a.AddressFamily == AddressFamily.InterNetwork && r != "0.0.0.0")
                        ip = r;
                }
                catch { /* LAN not set up: the serial number is enough */ }
            }
            string? who = BenchRegistry.InUseBy(ResourceName, serial, ip);
            if (who != null)
                throw new InvalidOperationException(
                    $"This instrument (serial {serial}) is already in use by {who}. Disconnect it there first.");
            BenchRegistry.Claim(ResourceName, serial, ip);
        }

        /// <summary>Sends a command that has no reply.</summary>
        public async Task WriteAsync(string command)
        {
            await _lock.WaitAsync();
            try
            {
                await Task.Run(() =>
                {
                    Pace();
                    Session.RawIO.Write(command + "\n");
                    _lastIo = DateTime.Now;
                    _lastWasWrite = true;
                });
            }
            finally { _lock.Release(); }
        }

        /// <summary>Sends a query and returns the reply without the line ending.</summary>
        public async Task<string> QueryAsync(string command)
        {
            await _lock.WaitAsync();
            try
            {
                return await Task.Run(() =>
                {
                    Pace();
                    Session.RawIO.Write(command + "\n");
                    try
                    {
                        string reply = Session.RawIO.ReadString();
                        _lastIo = DateTime.Now;
                        _lastWasWrite = false;
                        return reply.TrimEnd('\r', '\n');
                    }
                    catch (IOTimeoutException)
                    {
                        // Throw away any late reply, so it is not mistaken for the answer to the next question.
                        if (IsSocket) DrainSocket();
                        else { try { Session.Clear(); Thread.Sleep(200); } catch { } }
                        _lastIo = DateTime.Now;
                        // Name the command, so the log shows exactly what went unanswered.
                        throw new TimeoutException($"No reply to '{command}' within {TimeoutMs} ms.");
                    }
                });
            }
            finally { _lock.Release(); }
        }

        /// <summary>Reads and clears the supply's error queue. Returns any errors found.</summary>
        public async Task<List<string>> DrainErrorsAsync()
        {
            var errors = new List<string>();
            for (int i = 0; i < 20; i++)
            {
                string e = await QueryAsync(":SYSTem:ERRor?");
                if (e.StartsWith("0") || e.StartsWith("+0")) break;
                errors.Add(e);
            }
            return errors;
        }

        /// <summary>
        /// Sends a VISA device clear, which empties the supply's input and output buffers.
        /// Used to recover when a query times out.
        /// </summary>
        public async Task ClearAsync()
        {
            await _lock.WaitAsync();
            try
            {
                await Task.Run(() =>
                {
                    try { Session.Clear(); } catch { /* not supported on raw sockets */ }
                    Thread.Sleep(200);
                    _lastIo = DateTime.Now;
                });
            }
            finally { _lock.Release(); }
        }

        /// <summary>
        /// Returns the front panel to local control and closes the session.
        /// Waits for any command in progress and keeps the normal gap, so the supply
        /// is never left half-way through a command (that caused timeouts on reconnect).
        /// </summary>
        public void Close()
        {
            if (_session == null) return;
            _lock.Wait();
            try
            {
                try
                {
                    Pace();
                    _session.RawIO.Write(":SYSTem:LOCal\n");
                    Thread.Sleep(CommandGapMs);
                }
                catch { /* ignore on close */ }
                _session.Dispose();
            }
            finally
            {
                _session = null;
                ResourceName = "";
                _lastClosed = DateTime.Now;
                BenchRegistry.Release();
                _lock.Release();
            }
        }

        public void Dispose()
        {
            Close();
            _lock.Dispose();
        }

        private IMessageBasedSession Session =>
            _session ?? throw new InvalidOperationException("Not connected.");

        /// <summary>
        /// Raw sockets have no device clear: read and discard anything that arrives
        /// in the next moment instead.
        /// </summary>
        private void DrainSocket()
        {
            int old = Session.TimeoutMilliseconds;
            try
            {
                Session.TimeoutMilliseconds = 300;
                for (int i = 0; i < 10; i++) Session.RawIO.ReadString();   // stops when nothing more arrives
            }
            catch { /* nothing left to read */ }
            finally { Session.TimeoutMilliseconds = old; }
        }

        private void Pace()
        {
            int gap = _lastWasWrite ? _afterWriteGapMs : CommandGapMs;
            int wait = gap - (int)(DateTime.Now - _lastIo).TotalMilliseconds;
            if (wait > 0) Thread.Sleep(wait);
        }
    }
}
