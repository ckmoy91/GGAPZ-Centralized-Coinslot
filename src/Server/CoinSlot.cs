using System;
using System.Diagnostics;
using System.IO.Ports;
using System.Threading;

namespace Pisonet.Server
{
    // Snapshot of what the coin slot line is doing, for the admin page's
    // "What the slot is reading" panel.
    public class CoinSlotReading
    {
        public bool Enabled;
        public bool Open;
        public string Port = "";
        public string LastError = "";
        public bool LineKnown;
        public bool LineHigh;
        public bool InPulse;
        public int LastPulseMs;
        public double AvgPulseMs;
        public double AvgGapMs;
        public double TypicalPeriodMs;
        public double DebounceMs;
        public double MinPeriodMs;
        public long PulsesTotal;
        public long PulsesSinceStart;
        public int BurstsTotal;
        public int GlitchesIgnored;
        public int DoublesRejected;
        public long LastPulseAt;
        public long LastBurstAt;
        public int LastBurstPulses;
        public string LastBurstSource = "";
    }

    // Reads the central coin acceptor through the FTDI RS232 adapter.
    //
    // The acceptor switches its COIN output for every pulse (P1 = 1 pulse, P5 = 5,
    // P10 = 10, whatever it is programmed for). On a DB9 cable that pulse appears
    // on CTS, so this class watches one input pin and feeds it to PulseTracker,
    // which counts pulse starts, ignores contact chatter and rejects doubled
    // pulses (see PulseTracker.cs for the rules).
    //
    // Why polling: measured on the shop's own adapter, a 25 ms pulse with a
    // 25 ms gap was still counted exactly while every CPU core was busy, and a
    // CTS read costs about 2 microseconds. Polling costs nothing when idle
    // (1 ms sleeps) and switches to a tight spin for half a second after any
    // edge, so a fast pulse train cannot slip between samples.
    //
    // Pulses are grouped into bursts: money is reported once the line has been
    // quiet for BurstGapMs, which means one database row per coin drop instead
    // of one per pulse.
    public class CoinSlot
    {
        private const int BurstGapMs = 700;     // quiet time that ends a coin drop
        private const int RetryMs = 3000;

        private readonly object _gate = new object();
        private Thread _thread;
        private volatile bool _running;

        private volatile bool _enabled;
        private volatile string _port = "COM3";

        // What the server asks for: a burst of N pulses arrived.
        public Action<int> OnBurst;

        private SerialPort _sp;
        private volatile bool _open;
        private volatile string _lastError = "";

        public bool IsOpen { get { return _open; } }
        public string LastError { get { return _lastError; } }
        public string Port { get { return _port; } }
        public bool Enabled { get { return _enabled; } }

        private long _pulsesTotal;
        private long _pulsesToday;      // since the process started
        public long PulsesTotal { get { return Interlocked.Read(ref _pulsesTotal); } }
        public long PulsesSinceStart { get { return Interlocked.Read(ref _pulsesToday); } }

        // Everything the reader has measured, guarded for the admin snapshot.
        private readonly object _diagGate = new object();
        private bool _rLineKnown, _rLineHigh, _rInPulse;
        private int _rLastPulseMs;
        private double _rAvgPulseMs, _rAvgGapMs, _rPeriodMs, _rDebounceMs, _rMinPeriodMs;
        private int _rBursts;
        private int _rGlitches, _rDoubles;
        private long _rLastPulseAt, _rLastBurstAt;
        private int _rLastBurstPulses;
        private string _rLastBurstSource = "";

        public void Apply(bool enabled, string port)
        {
            if (string.IsNullOrEmpty(port)) port = "COM3";
            bool portChanged = !string.Equals(port, _port, StringComparison.OrdinalIgnoreCase);
            _enabled = enabled;
            _port = port;
            if (portChanged) Close();      // reopen on the new port
            Start();
        }

        public void Start()
        {
            lock (_gate)
            {
                if (_thread != null) return;
                _running = true;
                _thread = new Thread(Loop);
                _thread.IsBackground = true;
                _thread.Priority = ThreadPriority.AboveNormal;
                _thread.Name = "CoinSlot";
                _thread.Start();
            }
        }

        public void Stop()
        {
            _running = false;
            Thread t;
            lock (_gate) { t = _thread; _thread = null; }
            if (t != null) { try { t.Join(1500); } catch { } }
            Close();
        }

        public void Restart()
        {
            Close();
            _lastError = "";
        }

        // Called by the /coins/simulate test buttons: there was no hardware
        // pulse train, but the admin panel's diagnostics should say where the
        // last drop came from. Kept separate from the real slot counters.
        public void RecordSimulated(int pulses)
        {
            lock (_diagGate)
            {
                _rLastBurstAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                _rLastBurstPulses = pulses;
                _rLastBurstSource = "simulated";
            }
        }

        public CoinSlotReading Reading()
        {
            CoinSlotReading r = new CoinSlotReading();
            lock (_diagGate)
            {
                r.Enabled = _enabled;
                r.Open = _open;
                r.Port = _port ?? "";
                r.LastError = _lastError ?? "";
                r.LineKnown = _rLineKnown;
                r.LineHigh = _rLineHigh;
                r.InPulse = _rInPulse;
                r.LastPulseMs = _rLastPulseMs;
                r.AvgPulseMs = _rAvgPulseMs;
                r.AvgGapMs = _rAvgGapMs;
                r.TypicalPeriodMs = _rPeriodMs;
                r.DebounceMs = _rDebounceMs;
                r.MinPeriodMs = _rMinPeriodMs;
                r.BurstsTotal = _rBursts;
                r.GlitchesIgnored = _rGlitches;
                r.DoublesRejected = _rDoubles;
                r.LastPulseAt = _rLastPulseAt;
                r.LastBurstAt = _rLastBurstAt;
                r.LastBurstPulses = _rLastBurstPulses;
                r.LastBurstSource = _rLastBurstSource ?? "";
            }
            r.PulsesTotal = PulsesTotal;
            r.PulsesSinceStart = PulsesSinceStart;
            return r;
        }

        private void Close()
        {
            SerialPort sp = _sp;
            _sp = null;
            _open = false;
            if (sp != null)
            {
                try { sp.Close(); } catch { }
                try { sp.Dispose(); } catch { }
            }
            lock (_diagGate)
            {
                _rLineKnown = false;
                _rInPulse = false;
            }
        }

        private void Loop()
        {
            while (_running)
            {
                if (!_enabled) { Close(); Thread.Sleep(500); continue; }

                if (_sp == null)
                {
                    try
                    {
                        SerialPort sp = new SerialPort(_port, 9600, Parity.None, 8, StopBits.One);
                        sp.Handshake = Handshake.None;   // we drive nothing, we only read CTS
                        sp.ReadTimeout = 200;
                        sp.WriteTimeout = 200;
                        sp.DtrEnable = false;
                        sp.RtsEnable = true;             // holds pin 7 up: the rail the 10k pulls from
                        sp.Open();
                        _sp = sp;
                        _open = true;
                        _lastError = "";
                    }
                    catch (Exception ex)
                    {
                        _open = false;
                        _lastError = ex.Message;
                        Thread.Sleep(RetryMs);
                        continue;
                    }
                }

                try { ReadPulses(_sp); }
                catch (Exception ex)
                {
                    _lastError = ex.Message;
                    Close();
                    Thread.Sleep(RetryMs);
                }
            }
            Close();
        }

        // Watches CTS until the line goes quiet for BurstGapMs (or the port dies).
        private void ReadPulses(SerialPort sp)
        {
            Stopwatch sw = Stopwatch.StartNew();
            PulseTracker tracker = new PulseTracker();

            bool rawLast = sp.CtsHolding;      // line level when the port opened = idle
            tracker.Observe(rawLast, 0);
            Publish(tracker, rawLast, 0, false, 0, null);

            int burst = 0;
            long lastEdge = sw.ElapsedMilliseconds;
            bool hot = false;

            while (_running && _enabled && ReferenceEquals(sp, _sp))
            {
                long ms = sw.ElapsedMilliseconds;
                bool now = sp.CtsHolding;
                bool rawChanged = now != rawLast;
                long pulseUnix = 0;

                if (rawChanged)
                {
                    rawLast = now;
                    lastEdge = ms;          // any edge keeps the drop open
                    hot = true;
                }

                if (tracker.Observe(now, ms))
                {
                    burst++;
                    Interlocked.Increment(ref _pulsesTotal);
                    Interlocked.Increment(ref _pulsesToday);
                    pulseUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                    Publish(tracker, rawLast, pulseUnix, false, 0, null);
                }
                else if (rawChanged)
                {
                    Publish(tracker, rawLast, 0, false, 0, null);
                }

                long idle = ms - lastEdge;
                if (burst > 0 && idle >= BurstGapMs)
                {
                    int n = burst;
                    burst = 0;
                    hot = false;
                    Publish(tracker, rawLast, 0, true, n, "slot");
                    Action<int> cb = OnBurst;
                    if (cb != null) { try { cb(n); } catch { } }
                }
                else if (idle > 500 && !tracker.IsInPulse) hot = false;

                if (hot) Thread.SpinWait(400);
                else Thread.Sleep(1);
            }

            // Flush whatever was mid-flight when we stopped reading.
            if (burst > 0)
            {
                Publish(tracker, rawLast, 0, true, burst, "slot");
                Action<int> cb = OnBurst;
                if (cb != null) { try { cb(burst); } catch { } }
            }
        }

        private void Publish(PulseTracker tracker, bool lineHigh, long pulseUnix,
                             bool flush, int burstPulses, string source)
        {
            long wall = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            lock (_diagGate)
            {
                _rLineKnown = tracker.IsInitialized;
                _rLineHigh = lineHigh;
                _rInPulse = tracker.IsInPulse;
                _rLastPulseMs = tracker.LastPulseMs;
                _rAvgPulseMs = tracker.AvgPulseMs;
                _rAvgGapMs = tracker.AvgGapMs;
                _rPeriodMs = tracker.TypicalPeriodMs;
                _rDebounceMs = tracker.DebounceMs;
                _rMinPeriodMs = tracker.MinPeriodMs;
                _rGlitches = tracker.GlitchesIgnored;
                _rDoubles = tracker.DoublesRejected;
                if (pulseUnix > 0) _rLastPulseAt = pulseUnix;
                if (flush)
                {
                    _rBursts++;
                    _rLastBurstAt = wall;
                    _rLastBurstPulses = burstPulses;
                    _rLastBurstSource = source ?? "slot";
                }
            }
        }
    }
}
