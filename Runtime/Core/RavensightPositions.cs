using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace RealitySE
{
    /// <summary>
    /// Where the player is, as the game's position getter answers it for
    /// <see cref="RavensightClient.SamplePositions"/>: x and y in the game's own
    /// units and the level's name.
    /// </summary>
    public struct RavensightPosition
    {
        public double X;
        public double Y;
        public string Level;

        public RavensightPosition(double x, double y, string level)
        {
            X = x;
            Y = y;
            Level = level;
        }
    }

    // Sampled positions for Level heatmaps. Off until the settings or session
    // answer gives positionSampling.intervalSeconds and the game hands over a
    // getter. Driven by TickPositionSampling, which the component calls every
    // frame on the main thread, so the getter only ever runs there.
    public sealed partial class RavensightClient
    {
        /// <summary>The event name of one sample.</summary>
        public const string PositionEventName = "rs_position";
        /// <summary>The rs_kind of one sample.</summary>
        public const string PositionKind = "position";
        /// <summary>The most position samples one session sends.</summary>
        public const int MaxPositionSamples = 3600;

        /// <summary>The sampling intervals, in seconds, a game's settings may give. Anything else is off.</summary>
        public static readonly ReadOnlyCollection<int> PositionSampleSeconds =
            Array.AsReadOnly(new int[] { 2, 5, 10, 30, 60 });

        private readonly object _positionGate = new object();
        private Func<RavensightPosition?> _positionGetter;
        private int _positionIntervalSeconds;
        private int _positionTimerSeconds;
        private long _positionNextAtMs;
        private int _positionSamplesEpoch = -1;
        private int _positionSampleCount;
        private bool _positionShapeWarned;
        private bool _positionThrowWarned;
        private volatile bool _applicationPaused;

        /// <summary>The interval the server gave, in seconds; 0 is off.</summary>
        public int PositionSampleIntervalSeconds
        {
            get { lock (_positionGate) { return _positionIntervalSeconds; } }
        }

        /// <summary>True while a getter is set and the server's interval is on.</summary>
        public bool SamplingPositions
        {
            get { lock (_positionGate) { return _positionTimerSeconds > 0; } }
        }

        /// <summary>
        /// Samples where the player is, at the interval the game's settings
        /// give (absent or 0 is off, so nothing is sent until the studio turns
        /// it on). <paramref name="getPosition"/> returns a position, or null
        /// when there is nothing to sample (a menu, a cutscene). Each sample is
        /// one <c>rs_position</c> event with <c>rs_kind</c> <c>position</c>,
        /// queued through Track, so consent, the queue and batching apply. At
        /// most <see cref="MaxPositionSamples"/> a session, none while the
        /// client is inactive or the application is paused. Calling it again
        /// replaces the getter. Returns false for a null getter or after Dispose.
        /// </summary>
        public bool SamplePositions(Func<RavensightPosition?> getPosition)
        {
            if (getPosition == null || _disposed) return false;
            lock (_positionGate)
            {
                _positionGetter = getPosition;
                SyncPositionTimer();
            }
            return true;
        }

        /// <summary>Stops sampling positions. Safe to call at any time.</summary>
        public void StopSamplingPositions()
        {
            lock (_positionGate)
            {
                _positionGetter = null;
                SyncPositionTimer();
            }
        }

        /// <summary>
        /// The application was paused or resumed (OnApplicationPause). No
        /// position is sampled while paused.
        /// </summary>
        public void SetApplicationPaused(bool paused)
        {
            _applicationPaused = paused;
        }

        /// <summary>True while the application is paused or in the background.</summary>
        public bool ApplicationPaused
        {
            get { return _applicationPaused || _backgroundedAtMs > 0; }
        }

        /// <summary>
        /// Call once a frame on the main thread (the component does). Takes a
        /// sample when the interval has passed; never catches up on missed ticks.
        /// Returns true when a sample was queued.
        /// </summary>
        public bool TickPositionSampling()
        {
            Func<RavensightPosition?> getter;
            lock (_positionGate)
            {
                SyncPositionTimer();
                if (_positionTimerSeconds <= 0) return false;
                long now = _nowMs();
                if (now < _positionNextAtMs) return false;
                _positionNextAtMs = now + _positionTimerSeconds * 1000L;
                getter = _positionGetter;
            }
            return SamplePosition(getter);
        }

        /// <summary>Reads positionSampling: {intervalSeconds} from a settings or session answer. Absent or unknown is off.</summary>
        private void ApplyPositionSampling(object parsed)
        {
            Dictionary<string, object> root = RavensightJson.AsObject(parsed);
            object raw = null;
            Dictionary<string, object> value = root != null && root.TryGetValue("positionSampling", out raw)
                ? raw as Dictionary<string, object>
                : null;
            int seconds = 0;
            object given = null;
            // A JSON number only: the parser reads every number as a double.
            if (value != null && value.TryGetValue("intervalSeconds", out given) && given is double)
            {
                double number = (double)given;
                for (int i = 0; i < PositionSampleSeconds.Count; i++)
                {
                    if (number == PositionSampleSeconds[i]) seconds = PositionSampleSeconds[i];
                }
            }
            lock (_positionGate)
            {
                _positionIntervalSeconds = seconds;
                SyncPositionTimer();
            }
        }

        /// <summary>Starts, restarts or stops the timer to match the getter, the interval and Dispose. Call under the gate.</summary>
        private void SyncPositionTimer()
        {
            int seconds = _positionIntervalSeconds;
            bool want = _positionGetter != null && seconds > 0 && !_disposed;
            if (!want)
            {
                _positionTimerSeconds = 0;
                _positionNextAtMs = 0;
                return;
            }
            if (_positionTimerSeconds == seconds) return;
            _positionTimerSeconds = seconds;
            _positionNextAtMs = _nowMs() + seconds * 1000L;
        }

        /// <summary>One tick: asks the game where the player is and queues one sample. Never throws.</summary>
        private bool SamplePosition(Func<RavensightPosition?> getter)
        {
            if (getter == null || !IsActive || ApplicationPaused) return false;
            int epoch = _sessionEpoch;
            lock (_positionGate)
            {
                if (_positionSamplesEpoch != epoch)
                {
                    _positionSamplesEpoch = epoch;
                    _positionSampleCount = 0;
                }
                if (_positionSampleCount >= MaxPositionSamples) return false;
            }

            RavensightPosition? answer;
            try
            {
                answer = getter();
            }
            catch (Exception e)
            {
                if (!_positionThrowWarned)
                {
                    _positionThrowWarned = true;
                    WarnLine("Ravensight: SamplePositions: the position getter threw (" + e.GetType().Name +
                             "); no sample sent (further throws are not logged).");
                }
                return false;
            }
            if (!answer.HasValue) return false;
            RavensightPosition position = answer.Value;
            if (!IsFinite(position.X) || !IsFinite(position.Y) || string.IsNullOrEmpty(position.Level))
            {
                if (!_positionShapeWarned)
                {
                    _positionShapeWarned = true;
                    WarnLine("Ravensight: SamplePositions: the getter must return finite X and Y and a level name, " +
                             "or null; no sample sent (further bad positions are not logged).");
                }
                return false;
            }

            if (!Track(PositionEventName, RavensightTyped.Position(position.X, position.Y, position.Level).Data)) return false;
            lock (_positionGate)
            {
                if (_positionSamplesEpoch == epoch) _positionSampleCount++;
            }
            return true;
        }

        private static bool IsFinite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }
    }
}
