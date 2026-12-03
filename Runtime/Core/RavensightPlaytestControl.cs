using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace RealitySE
{
    /// <summary>
    /// The playtest pause hook, engine free: lets a Ravensight playtest freeze
    /// the game's clock between the playtester's decisions. Contract:
    /// docs/playtest/PAUSE_HOOK_CONTRACT.md in the platform repository, vectors
    /// in Tests/Editor/Core/pause-hook-vectors.json.
    ///
    /// It starts only when the playtest runner launched the game with
    /// RAVENSIGHT_PLAYTEST_CONTROL, RAVENSIGHT_PLAYTEST_TOKEN and
    /// RAVENSIGHT_PLAYTEST_RUN_ID set, on a desktop platform. A player's build
    /// never has them. It sends nothing to Ravensight.
    /// </summary>
    public static class RavensightPlaytestControl
    {
        public const int Protocol = 1;
        public const int MaxLineBytes = 65536;
        public const int ConnectAttempts = 40;
        public const int ConnectIntervalMs = 250;

        private static readonly Regex ControlPattern = new Regex(
            "\\Atcp://127\\.0\\.0\\.1:([1-9][0-9]{0,4})/([0-9a-f]{64})\\z", RegexOptions.CultureInvariant);

        /// <summary>
        /// Parses RAVENSIGHT_PLAYTEST_CONTROL: true with the port and nonce only
        /// for exactly tcp://127.0.0.1:&lt;port&gt;/&lt;64 lower case hex&gt;.
        /// </summary>
        public static bool TryParse(string value, out int port, out string nonce)
        {
            port = 0;
            nonce = null;
            if (value == null) return false;
            Match m = ControlPattern.Match(value);
            if (!m.Success) return false;
            int p;
            if (!int.TryParse(m.Groups[1].Value, out p) || p < 1 || p > 65535) return false;
            port = p;
            nonce = m.Groups[2].Value;
            return true;
        }

        /// <summary>True for exactly 64 lower case hex characters (a nonce, challenge or proof).</summary>
        public static bool IsHex64(object value)
        {
            string s = value as string;
            if (s == null || s.Length != 64) return false;
            for (int i = 0; i < 64; i++)
            {
                char c = s[i];
                if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))) return false;
            }
            return true;
        }

        /// <summary>
        /// proof(label, challenge): HMAC-SHA256 keyed with the nonce's 32 bytes
        /// over "label|challenge", as lower case hex.
        /// </summary>
        public static string Proof(string nonceHex, string label, string challenge)
        {
            byte[] key = new byte[nonceHex.Length / 2];
            for (int i = 0; i < key.Length; i++) key[i] = Convert.ToByte(nonceHex.Substring(i * 2, 2), 16);
            using (HMACSHA256 hmac = new HMACSHA256(key))
            {
                return Hex(hmac.ComputeHash(Encoding.UTF8.GetBytes(label + "|" + challenge)));
            }
        }

        /// <summary>Constant time comparison of two well formed hex strings.</summary>
        public static bool SameHex(object a, object b)
        {
            if (!IsHex64(a) || !IsHex64(b)) return false;
            byte[] left = Encoding.ASCII.GetBytes((string)a);
            byte[] right = Encoding.ASCII.GetBytes((string)b);
            if (left.Length != right.Length) return false;
            int diff = 0;
            for (int i = 0; i < left.Length; i++) diff |= left[i] ^ right[i];
            return diff == 0;
        }

        /// <summary>32 bytes from a cryptographic generator, as hex.</summary>
        public static string NewChallenge()
        {
            byte[] bytes = new byte[32];
            using (RandomNumberGenerator rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            return Hex(bytes);
        }

        private static string Hex(byte[] bytes)
        {
            StringBuilder sb = new StringBuilder(bytes.Length * 2);
            foreach (byte b in bytes) sb.Append(b.ToString("x2"));
            return sb.ToString();
        }

        /// <summary>
        /// Step 3 of the handshake: the game's check of the runner's answer to
        /// its hello. Returns the game_proof to send, or null to close and resume.
        /// </summary>
        public static string VerifyRunnerAnswer(object message, string nonceHex, string gameChallenge)
        {
            Dictionary<string, object> m = message as Dictionary<string, object>;
            if (m == null) return null;
            object jsonrpc, id, result;
            m.TryGetValue("jsonrpc", out jsonrpc);
            m.TryGetValue("id", out id);
            m.TryGetValue("result", out result);
            if (!"2.0".Equals(jsonrpc) || m.ContainsKey("method") || RavensightTimeCore.IntOrNull(id) != 0) return null;
            Dictionary<string, object> r = result as Dictionary<string, object>;
            if (r == null) return null;
            object protocol, runnerProof, runnerChallenge;
            r.TryGetValue("protocol", out protocol);
            r.TryGetValue("runner_proof", out runnerProof);
            r.TryGetValue("runner_challenge", out runnerChallenge);
            if (RavensightTimeCore.IntOrNull(protocol) != Protocol) return null;
            if (!SameHex(runnerProof, Proof(nonceHex, "runner", gameChallenge))) return null;
            if (!IsHex64(runnerChallenge) || (string)runnerChallenge == gameChallenge) return null;
            return Proof(nonceHex, "game", (string)runnerChallenge);
        }

        /// <summary>
        /// The hello's pause_mode, unscaled_time and capabilities (contract
        /// section 3, the vectors' hello_modes). Unity always has an engine
        /// clock; the argument keeps the rule whole: "none" (no engine clock,
        /// no handler) says unknown and lists nothing, whatever the game declared.
        /// </summary>
        public static Dictionary<string, object> HelloMode(bool engineClock, bool hooked, bool unscaledTimeStops)
        {
            Dictionary<string, object> mode = new Dictionary<string, object>();
            if (hooked)
            {
                mode["pause_mode"] = "callback";
                mode["unscaled_time"] = unscaledTimeStops ? "stops" : "keeps_running";
            }
            else if (engineClock)
            {
                mode["pause_mode"] = "engine";
                mode["unscaled_time"] = "keeps_running";
            }
            else
            {
                mode["pause_mode"] = "none";
                mode["unscaled_time"] = "unknown";
                mode["capabilities"] = new List<object>();
                return mode;
            }
            mode["capabilities"] = new List<object> { "pause", "resume", "time_scale", "advance", "state" };
            return mode;
        }

        /// <summary>Whether the channel may start (contract section 1).</summary>
        public static bool ShouldActivate(Func<string, string> env, string platform, bool switchedOff)
        {
            if (switchedOff || platform != "desktop" || env == null) return false;
            if (string.IsNullOrEmpty(env("RAVENSIGHT_PLAYTEST_TOKEN"))) return false;
            if (string.IsNullOrEmpty(env("RAVENSIGHT_PLAYTEST_RUN_ID"))) return false;
            int port;
            string nonce;
            return TryParse(env("RAVENSIGHT_PLAYTEST_CONTROL"), out port, out nonce);
        }
    }

    /// <summary>
    /// The engine neutral state machine every SDK shares. <c>apply</c> gets
    /// the scale the game should run at (0 paused) whenever it changes and
    /// returns false to refuse it.
    /// </summary>
    public sealed class RavensightTimeCore
    {
        public const int TimeoutDefault = 30000;
        public const int TimeoutMin = 1000;
        public const int TimeoutMax = 300000;
        public const int AdvanceMin = 1;
        public const int AdvanceMax = 10000;
        public const double GuardExtra = 5000.0;

        private readonly Func<double, bool> _apply;
        private readonly List<Dictionary<string, object>> _out = new List<Dictionary<string, object>>();
        private double _realNow;
        private double _watchdogAt = -1;
        private int _timeoutMs = TimeoutDefault;
        private Advance _advance;

        private sealed class Advance
        {
            public long Id;
            public int Ms;
            public int Timeout;
            public double StartClock;
            public double StartReal;
            public double Guard;
        }

        public RavensightTimeCore(double initialScale = 1.0, Func<double, bool> apply = null)
        {
            Scale = initialScale;
            InitialScale = initialScale;
            _apply = apply;
        }

        public bool Paused { get; private set; }
        public double Scale { get; private set; }
        public double InitialScale { get; private set; }
        public double ClockMs { get; private set; }
        public long Frames { get; private set; }
        public bool Busy { get { return _advance != null; } }

        /// <summary>
        /// The game's 3D view for <c>state</c> with <c>view3d: true</c> (contract
        /// section 9), or null when the game offers none. Called on the thread
        /// that ticks the channel.
        /// </summary>
        public Func<RavensightView3d> ViewProvider { get; set; }
        public double EngineScale { get { return Paused ? 0.0 : Scale; } }

        public Dictionary<string, object> State()
        {
            return new Dictionary<string, object>
            {
                { "paused", Paused }, { "scale", Scale }, { "clock_ms", ClockMs }, { "frame", Frames }
            };
        }

        public List<Dictionary<string, object>> Take()
        {
            List<Dictionary<string, object>> taken = new List<Dictionary<string, object>>(_out);
            _out.Clear();
            return taken;
        }

        /// <summary>An integral JSON number as a long, anything else null.</summary>
        public static long? IntOrNull(object value)
        {
            if (value is double)
            {
                double d = (double)value;
                if (!double.IsNaN(d) && !double.IsInfinity(d) && Math.Floor(d) == d && Math.Abs(d) < 9e15) return (long)d;
                return null;
            }
            if (value is int) return (int)value;
            if (value is long) return (long)value;
            return null;
        }

        private static Dictionary<string, object> Error(object id, int code, string message)
        {
            return new Dictionary<string, object>
            {
                { "jsonrpc", "2.0" }, { "id", id },
                { "error", new Dictionary<string, object> { { "code", code }, { "message", message } } }
            };
        }

        private Dictionary<string, object> Ok(long id)
        {
            return new Dictionary<string, object> { { "jsonrpc", "2.0" }, { "id", id }, { "result", State() } };
        }

        private void Arm(int timeout)
        {
            _timeoutMs = timeout;
            _watchdogAt = _realNow + timeout;
        }

        private bool Move(bool paused, double scale)
        {
            double target = paused ? 0.0 : scale;
            if (_apply != null && Math.Abs(target - EngineScale) > 1e-9)
            {
                bool ok;
                try { ok = _apply(target); }
                catch (Exception) { ok = false; }
                if (!ok) return false;
            }
            Paused = paused;
            Scale = scale;
            return true;
        }

        private Dictionary<string, object> Timeout(Dictionary<string, object> p, long id, out int timeout)
        {
            timeout = TimeoutDefault;
            if (!p.ContainsKey("timeout_ms")) return null;
            long? t = IntOrNull(p["timeout_ms"]);
            if (t == null || t < TimeoutMin || t > TimeoutMax) return Error(id, -32602, "timeout_ms out of range");
            timeout = (int)t.Value;
            return null;
        }

        /// <summary>
        /// Handles one request; returns the answer, or null when it is deferred
        /// (advance answers from Frame() once the game time has run).
        /// </summary>
        public Dictionary<string, object> Handle(object request)
        {
            Dictionary<string, object> r = request as Dictionary<string, object>;
            if (r == null) return Error(null, -32600, "invalid request");
            object rawId;
            r.TryGetValue("id", out rawId);
            long? maybeId = IntOrNull(rawId);
            object method;
            r.TryGetValue("method", out method);
            if (maybeId == null || !(method is string)) return Error(rawId, -32600, "invalid request");
            long id = maybeId.Value;
            Dictionary<string, object> p = new Dictionary<string, object>();
            if (r.ContainsKey("params"))
            {
                p = r["params"] as Dictionary<string, object>;
                if (p == null) return Error(id, -32602, "params must be an object");
            }
            int timeout;
            Dictionary<string, object> bad;
            switch ((string)method)
            {
                case "pause":
                    bad = Timeout(p, id, out timeout);
                    if (bad != null) return bad;
                    if (!Move(true, Scale)) return Error(id, -32000, "the game refused to pause");
                    Arm(timeout);
                    return Ok(id);
                case "resume":
                    if (!Move(false, Scale)) return Error(id, -32000, "the game refused to resume");
                    _watchdogAt = -1;
                    return Ok(id);
                case "time_scale":
                {
                    object s;
                    p.TryGetValue("scale", out s);
                    if (!(s is double) || double.IsNaN((double)s) || (double)s <= 0.0 || (double)s > 1.0)
                        return Error(id, -32602, "scale must be above 0 and at most 1");
                    if (!Move(Paused, (double)s)) return Error(id, -32000, "the game refused the scale");
                    return Ok(id);
                }
                case "advance":
                {
                    object rawMs;
                    p.TryGetValue("ms", out rawMs);
                    long? ms = IntOrNull(rawMs);
                    if (ms == null || ms < AdvanceMin || ms > AdvanceMax) return Error(id, -32602, "ms out of range");
                    bad = Timeout(p, id, out timeout);
                    if (bad != null) return bad;
                    if (!Move(false, Scale)) return Error(id, -32000, "the game refused to run");
                    _watchdogAt = -1;
                    _advance = new Advance
                    {
                        Id = id, Ms = (int)ms.Value, Timeout = timeout, StartClock = ClockMs, StartReal = _realNow,
                        Guard = ms.Value / Scale + GuardExtra
                    };
                    return null;
                }
                case "state":
                {
                    object wantView;
                    p.TryGetValue("view3d", out wantView);
                    if (p.ContainsKey("view3d") && !(wantView is bool)) return Error(id, -32602, "view3d must be true or false");
                    if (Paused && _watchdogAt >= 0) Arm(_timeoutMs);
                    Dictionary<string, object> answer = Ok(id);
                    Func<RavensightView3d> provider = ViewProvider;
                    if (true.Equals(wantView) && provider != null)
                        ((Dictionary<string, object>)answer["result"])["view3d"] = RavensightView3dWire.Answer(provider);
                    return answer;
                }
                default:
                    return Error(id, -32601, "unknown method");
            }
        }

        private void FinishAdvance(bool cutShort)
        {
            Advance done = _advance;
            _advance = null;
            Move(true, Scale);
            Arm(done.Timeout);
            Dictionary<string, object> result = State();
            result["advanced_ms"] = ClockMs - done.StartClock;
            if (cutShort) result["cut_short"] = true;
            _out.Add(new Dictionary<string, object> { { "jsonrpc", "2.0" }, { "id", done.Id }, { "result", result } });
        }

        /// <summary>
        /// One engine frame: real milliseconds, and the game milliseconds the
        /// engine ran (worked out from the scale when null).
        /// </summary>
        public void Frame(double realMs, double? scaledMs = null)
        {
            _realNow += realMs;
            Frames += 1;
            ClockMs += scaledMs.HasValue ? scaledMs.Value : (Paused ? 0.0 : realMs * Scale);
            if (_advance != null)
            {
                if (ClockMs - _advance.StartClock >= _advance.Ms) FinishAdvance(false);
                else if (_realNow - _advance.StartReal >= _advance.Guard) FinishAdvance(true);
            }
            else if (Paused && _watchdogAt >= 0 && _realNow >= _watchdogAt)
            {
                bool refused = ForceResume(Scale);
                _watchdogAt = -1;
                _out.Add(new Dictionary<string, object>
                {
                    { "jsonrpc", "2.0" }, { "method", "auto_resumed" },
                    { "params", new Dictionary<string, object> { { "reason", "timeout" }, { "clock_ms", ClockMs }, { "handler_refused", refused } } }
                });
            }
        }

        /// <summary>
        /// Ends a pause whatever the game answers (contract section 4, rules 1
        /// and 2): the handler is asked once, and the state runs at the given
        /// scale even when it refuses or throws. True when it refused.
        /// </summary>
        private bool ForceResume(double scale)
        {
            bool refused = !Move(false, scale);
            Paused = false;
            Scale = scale;
            return refused;
        }

        /// <summary>The runner is gone: the game's own clock comes back, whatever the handler answers.</summary>
        public void DisconnectRunner()
        {
            _advance = null;
            _watchdogAt = -1;
            ForceResume(InitialScale);
        }
    }

    /// <summary>
    /// The game's end of the channel: connects to the runner on 127.0.0.1,
    /// runs the mutual handshake, then answers requests from a <see cref="RavensightTimeCore"/>.
    /// Call <see cref="Tick"/> once a frame on the main thread; it never blocks
    /// on the runner.
    /// </summary>
    public sealed class RavensightPlaytestChannel : IDisposable
    {
        private readonly int _port;
        private readonly string _nonce;
        private readonly Func<Dictionary<string, object>> _hello;
        private readonly List<byte> _buffer = new List<byte>();
        private readonly Queue<object> _queue = new Queue<object>();
        private Socket _socket;
        private Task _connecting;
        private int _attempts;
        private double _nextAttemptMs;
        private double _realNow;
        private bool _helloSent;
        // Fresh for this connection; the nonce itself is never sent.
        private readonly string _gameChallenge = RavensightPlaytestControl.NewChallenge();

        public RavensightPlaytestChannel(int port, string nonce, RavensightTimeCore core, Func<Dictionary<string, object>> hello)
        {
            _port = port;
            _nonce = nonce;
            Core = core;
            _hello = hello;
        }

        public RavensightTimeCore Core { get; private set; }
        public bool Authenticated { get; private set; }
        public bool Closed { get; private set; }

        /// <summary>
        /// The hello params: the fixed part plus <see cref="RavensightPlaytestControl.HelloMode"/>'s
        /// pause_mode, unscaled_time and capabilities. The caller adds sdk and engine.
        /// </summary>
        public Dictionary<string, object> HelloParams(string runId, Dictionary<string, object> mode)
        {
            Dictionary<string, object> p = new Dictionary<string, object>
            {
                { "protocol", RavensightPlaytestControl.Protocol }, { "game_challenge", _gameChallenge }, { "run_id", runId },
                { "clock_ms", Core.ClockMs }, { "frame", Core.Frames }
            };
            foreach (KeyValuePair<string, object> kv in mode) p[kv.Key] = kv.Value;
            return p;
        }

        public void Tick(double realMs, double? scaledMs)
        {
            if (Closed) return;
            _realNow += realMs;
            try
            {
                if (!Pump()) return;
                Core.Frame(realMs, scaledMs);
                foreach (Dictionary<string, object> m in Core.Take()) Send(m);
                while (Authenticated && !Core.Busy && _queue.Count > 0 && !Closed)
                {
                    Dictionary<string, object> answer = Core.Handle(_queue.Dequeue());
                    if (answer != null) Send(answer);
                }
            }
            catch (Exception)
            {
                // Nothing from the runner may break the game: close and resume.
                Close();
            }
        }

        private bool Pump()
        {
            if (_socket == null)
            {
                if (_realNow < _nextAttemptMs) return true;
                if (_attempts >= RavensightPlaytestControl.ConnectAttempts) { Close(); return false; }
                _attempts++;
                _nextAttemptMs = _realNow + RavensightPlaytestControl.ConnectIntervalMs;
                _socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                _socket.NoDelay = true;
                _connecting = _socket.ConnectAsync(new IPEndPoint(IPAddress.Loopback, _port));
                return true;
            }
            if (_connecting != null)
            {
                if (!_connecting.IsCompleted) return true;
                bool failed = _connecting.IsFaulted || _connecting.IsCanceled;
                _connecting = null;
                if (failed)
                {
                    _socket.Dispose();
                    _socket = null;
                    return true;
                }
            }
            if (!_helloSent)
            {
                _helloSent = true;
                Send(_hello());
                if (Closed) return false;
            }
            if (_socket.Poll(0, SelectMode.SelectRead))
            {
                int available = _socket.Available;
                if (available == 0) { Close(); return false; } // the runner closed
                byte[] chunk = new byte[Math.Min(available, MaxChunk)];
                int read = _socket.Receive(chunk);
                if (read <= 0) { Close(); return false; }
                for (int i = 0; i < read; i++) _buffer.Add(chunk[i]);
            }
            while (true)
            {
                int end = _buffer.IndexOf((byte)10);
                if (end == -1)
                {
                    if (_buffer.Count > RavensightPlaytestControl.MaxLineBytes) { Close(); return false; }
                    break;
                }
                if (end > RavensightPlaytestControl.MaxLineBytes) { Close(); return false; }
                string line;
                try { line = new UTF8Encoding(false, true).GetString(_buffer.GetRange(0, end).ToArray()); }
                catch (ArgumentException) { Close(); return false; }
                _buffer.RemoveRange(0, end + 1);
                Dictionary<string, object> message = RavensightJson.Parse(line) as Dictionary<string, object>;
                if (message == null) { Close(); return false; }
                if (!Authenticated)
                {
                    // Step 3: the runner must prove the nonce before anything is obeyed.
                    string gameProof = RavensightPlaytestControl.VerifyRunnerAnswer(message, _nonce, _gameChallenge);
                    if (gameProof == null) { Close(); return false; }
                    Send(new Dictionary<string, object>
                    {
                        { "jsonrpc", "2.0" }, { "method", "hello_proof" },
                        { "params", new Dictionary<string, object> { { "game_proof", gameProof } } }
                    });
                    if (Closed) return false;
                    Authenticated = true;
                    continue;
                }
                _queue.Enqueue(message);
            }
            return true;
        }

        private const int MaxChunk = 65536;

        private void Send(Dictionary<string, object> message)
        {
            if (_socket == null || Closed) return;
            byte[] bytes = Encoding.UTF8.GetBytes(RavensightJson.Write(message) + "\n");
            try { _socket.Send(bytes); }
            catch (Exception) { Close(); }
        }

        /// <summary>Ends the channel for good and gives the game its own clock back.</summary>
        public void Close()
        {
            if (Closed) return;
            Closed = true;
            Core.DisconnectRunner();
            if (_socket != null)
            {
                try { _socket.Dispose(); } catch (Exception) { }
                _socket = null;
            }
        }

        public void Dispose()
        {
            Close();
        }
    }
}
