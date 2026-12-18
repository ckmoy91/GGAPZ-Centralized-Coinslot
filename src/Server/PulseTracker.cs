using System;

namespace Pisonet.Server
{
    // Pure pulse-train reader for the coin acceptor line. It has no COM port,
    // no timer and no I/O so the counting rules can be tested with a simulated
    // signal (see dist\pulsetest).
    //
    // Rules (1.0.12):
    //  - A pulse is counted when the line LEAVES its idle level (the pulse
    //    starts), never when it returns. Counting every level change - the old
    //    reader - meant one 25 ms pulse produced two counts, and pulses that
    //    ran into each other were misread.
    //  - Contact chatter is ignored with a debounce window that adapts to the
    //    pulse widths actually measured ("self-correction": short or long
    //    pulses both work without changing a setting).
    //  - A doubled pulse (one coin producing two pulse starts too close
    //    together) is rejected using the learned start-to-start period, so
    //    nobody gets free time and the shop does not lose money.
    public class PulseTracker
    {
        // Pulses further apart than this start a new coin drop, so the gap
        // between two coins is not mistaken for a pulse gap.
        public const int BurstGapMs = 600;
        private const int HistorySize = 6;

        private bool _init;
        private bool _idle;          // line level while no pulse is arriving
        private bool _stable;        // debounced current line level
        private bool _candidate;     // level waiting to survive the debounce
        private long _candidateSince;
        private bool _inPulse;
        private bool _currentRejected;

        private long _pulseStartAt;
        private long _lastCountedStartAt;
        private long _lastCountedEndAt;
        private long _lastPulseAtMs;

        private bool _haveWidth;
        private bool _haveGap;
        private double _avgPulseMs;
        private double _avgGapMs;
        private int _lastPulseMs;

        private readonly int[] _periods = new int[HistorySize];
        private int _periodCount;
        private int _periodNext;

        private int _pulses;
        private int _rawEdges;
        private int _glitches;
        private int _doubles;

        public void Reset()
        {
            _init = false;
            _idle = false;
            _stable = false;
            _candidate = false;
            _candidateSince = 0;
            _inPulse = false;
            _currentRejected = false;
            _pulseStartAt = 0;
            _lastCountedStartAt = 0;
            _lastCountedEndAt = 0;
            _lastPulseAtMs = 0;
            _haveWidth = false;
            _haveGap = false;
            _avgPulseMs = 0;
            _avgGapMs = 0;
            _lastPulseMs = 0;
            _periodCount = 0;
            _periodNext = 0;
            _pulses = 0;
            _rawEdges = 0;
            _glitches = 0;
            _doubles = 0;
            for (int i = 0; i < _periods.Length; i++) _periods[i] = 0;
        }

        public bool IsInitialized { get { return _init; } }
        public bool IdleLevel { get { return _idle; } }
        public bool StableLevel { get { return _stable; } }
        public bool IsInPulse { get { return _inPulse; } }
        public int Pulses { get { return _pulses; } }
        public int RawEdges { get { return _rawEdges; } }
        public int GlitchesIgnored { get { return _glitches; } }
        public int DoublesRejected { get { return _doubles; } }
        public int LastPulseMs { get { return _lastPulseMs; } }
        public double AvgPulseMs { get { return _avgPulseMs; } }
        public double AvgGapMs { get { return _avgGapMs; } }
        public bool HasPulseWidth { get { return _haveWidth; } }
        public bool HasGap { get { return _haveGap; } }
        public long LastPulseAtMs { get { return _lastPulseAtMs; } }

        // Debounce window: a fraction of the measured pulse width, clamped so
        // a very short pulse is still seen and a long pulse does not blind us.
        public double DebounceMs
        {
            get
            {
                if (!_haveWidth) return 1.0;
                double d = _avgPulseMs * 0.15;
                if (d < 1.0) d = 1.0;
                if (d > 8.0) d = 8.0;
                return d;
            }
        }

        // Anything closer than this to the previous counted pulse start is
        // treated as bounce / a doubled pulse rather than a real pulse.
        public double MinPeriodMs
        {
            get
            {
                double floor = _haveWidth ? _avgPulseMs * 0.25 : 2.0;
                if (floor < 1.5) floor = 1.5;
                if (floor > 8.0) floor = 8.0;
                double rel = _periodCount >= 2 ? MedianPeriodMs() * 0.45 : 0;
                return rel > floor ? rel : floor;
            }
        }

        public double TypicalPeriodMs
        {
            get
            {
                if (_periodCount == 0) return 0;
                if (_periodCount == 1) return _periods[0];
                return MedianPeriodMs();
            }
        }

        // Feed the current line level and a monotonic millisecond timestamp.
        // Returns true only on the sample where a new pulse is counted.
        public bool Observe(bool level, long nowMs)
        {
            if (!_init)
            {
                _init = true;
                _idle = level;
                _stable = level;
                _candidate = level;
                _candidateSince = nowMs;
                return false;
            }

            if (level == _stable)
            {
                // A candidate that vanished before the debounce ended was a
                // glitch (contact chatter), not a pulse.
                if (_candidate != _stable) _glitches++;
                _candidate = level;
                _candidateSince = nowMs;
                return false;
            }

            if (level != _candidate)
            {
                _candidate = level;
                _candidateSince = nowMs;
            }

            long debounce = (long)Math.Ceiling(DebounceMs);
            if (debounce < 1) debounce = 1;
            if (nowMs - _candidateSince < debounce) return false;

            // The new level held for the whole debounce window: accept the edge.
            _rawEdges++;
            _stable = level;
            _candidateSince = nowMs;

            if (level != _idle)
            {
                if (_inPulse) return false;   // already inside a pulse
                _inPulse = true;
                _pulseStartAt = nowMs;
                _currentRejected = false;

                long period = _lastCountedStartAt > 0 ? nowMs - _lastCountedStartAt : long.MaxValue;
                bool withinBurst = period > 0 && period <= BurstGapMs;

                if (withinBurst)
                {
                    // Too soon after the previous counted pulse? Either the
                    // line is still chattering or the coin produced a double.
                    if (period < MinPeriodMs)
                    {
                        _doubles++;
                        _currentRejected = true;
                        return false;
                    }

                    _pulses++;
                    _lastPulseAtMs = nowMs;
                    _lastPulseMs = 0;
                    RecordPeriod((int)period);

                    if (_lastCountedEndAt > 0)
                    {
                        long gap = nowMs - _lastCountedEndAt;
                        if (gap >= 0 && gap <= BurstGapMs)
                        {
                            _avgGapMs = _haveGap ? _avgGapMs * 0.75 + gap * 0.25 : gap;
                            _haveGap = true;
                        }
                    }
                    _lastCountedStartAt = nowMs;
                    return true;
                }

                // First pulse of a new drop: always counted. The period across
                // the long gap between coins is not learned.
                _pulses++;
                _lastPulseAtMs = nowMs;
                _lastPulseMs = 0;
                _lastCountedStartAt = nowMs;
                return true;
            }

            // Back to the idle level: the pulse ended. Measure its width.
            if (_inPulse)
            {
                _inPulse = false;
                long width = nowMs - _pulseStartAt;
                if (width >= 0 && width <= 3000)
                {
                    _lastPulseMs = (int)Math.Round((double)width);
                    if (!_currentRejected)
                    {
                        _lastCountedEndAt = nowMs;
                        _avgPulseMs = _haveWidth ? _avgPulseMs * 0.75 + width * 0.25 : width;
                        _haveWidth = true;
                    }
                }
            }
            return false;
        }

        private void RecordPeriod(int p)
        {
            if (p <= 0) return;
            _periods[_periodNext] = p;
            _periodNext = (_periodNext + 1) % HistorySize;
            if (_periodCount < HistorySize) _periodCount++;
        }

        private double MedianPeriodMs()
        {
            int n = _periodCount;
            if (n <= 0) return 0;
            int[] copy = new int[n];
            for (int i = 0; i < n; i++) copy[i] = _periods[i];
            Array.Sort(copy);
            if ((n & 1) == 1) return copy[n / 2];
            return (copy[n / 2 - 1] + copy[n / 2]) / 2.0;
        }
    }
}
