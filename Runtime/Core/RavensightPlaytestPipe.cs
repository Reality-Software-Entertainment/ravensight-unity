using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace RealitySE
{
    /// <summary>
    /// The playtest frames link, engine free: the wire the Ravensight playtest
    /// CLI uses to see a Unity game's own rendered frames and to send it input
    /// as the game's own devices, with no screen recording and no operating
    /// system input. The same lines as the Unreal SDK's RavensightPlaytest
    /// module, over a loopback TCP connection instead of an inherited pipe
    /// (a Unity player has no portable way to read an inherited descriptor).
    ///
    /// It starts only when the CLI launched the game with
    /// RAVENSIGHT_PLAYTEST_FRAMES=tcp://127.0.0.1:&lt;port&gt;/&lt;nonce&gt;, in a
    /// desktop player. A player's build never has it. It sends nothing to
    /// Ravensight and writes no file.
    ///
    /// Handshake (the nonce never crosses the socket; HMAC as the pause hook):
    ///   game   "RSPTA hello &lt;game_challenge&gt;"
    ///   runner "RSPTA proof &lt;proof('frames-runner', game_challenge)&gt; &lt;runner_challenge&gt;"
    ///   game   "RSPTA proof &lt;proof('frames-game', runner_challenge)&gt;" then "RSPT1 hello 4 &lt;capabilities&gt;"
    /// Requests and answers after it (one line each, a PNG after a frame header):
    ///   frame &lt;seq&gt;                                  RSPT1 frame &lt;seq&gt; &lt;w&gt; &lt;h&gt; &lt;bytes&gt; + PNG
    ///   pointer &lt;seq&gt; move|down|up left|right|middle &lt;x&gt; &lt;y&gt;   RSPT1 ok &lt;seq&gt;
    ///   look &lt;seq&gt; &lt;dx&gt; &lt;dy&gt;                         mouse moved by an amount (right and down positive)
    ///   wheel &lt;seq&gt; &lt;x&gt; &lt;y&gt; &lt;thousandths of a notch&gt;    up positive
    ///   pad &lt;seq&gt; &lt;buttons&gt; &lt;lx&gt; &lt;ly&gt; &lt;rx&gt; &lt;ry&gt;        standard mapping bits, sticks in thousandths, Y up
    ///   key &lt;seq&gt; down|up &lt;code&gt;                       a W3C KeyboardEvent.code (KeyW, ArrowUp, ShiftLeft)
    ///   text &lt;seq&gt; &lt;hex of UTF-8&gt;                       typed characters
    ///   touch &lt;seq&gt; &lt;finger&gt; down|move|up &lt;x&gt; &lt;y&gt;     one finger of a touch screen
    ///   names &lt;seq&gt;                                  RSPT1 names &lt;seq&gt; &lt;count&gt; &lt;name&gt;...
    ///   locate &lt;seq&gt; &lt;name&gt;                          RSPT1 at &lt;seq&gt; &lt;target xyz&gt; &lt;camera xyz&gt; &lt;forward xyz&gt; &lt;radius&gt;
    ///   logs &lt;seq&gt;                                   RSPT1 logs &lt;seq&gt; &lt;count&gt; &lt;error|exception|assert&gt;:&lt;hex of UTF-8&gt;...
    ///                                                 the errors the game logged since the last ask, oldest first
    ///   any                                           RSPT1 error &lt;seq&gt; &lt;reason&gt;
    /// Points are pixels of the most recent frame, from its top left.
    /// </summary>
    public static class RavensightPlaytestPipe
    {
        public const int Version = 4;
        public const string EnvName = "RAVENSIGHT_PLAYTEST_FRAMES";
        public const int MaxLineBytes = 8192;
        public const int MaxLook = 4000;
        public const int MaxWheel = 100000;
        public const int MaxAxis = 1000;
        public const int MaxPixel = 99999;
        public const int MaxTextChars = 2000;
        public const int MaxFingers = 10;
        public const int MaxNames = 32;
        public const string RunnerLabel = "frames-runner";
        public const string GameLabel = "frames-game";

        private static readonly Regex EndpointPattern = new Regex(
            "\\Atcp://127\\.0\\.0\\.1:([1-9][0-9]{0,4})/([0-9a-f]{64})\\z", RegexOptions.CultureInvariant);
        private static readonly Regex NamePattern = new Regex("\\A[A-Za-z0-9_.-]{1,32}\\z", RegexOptions.CultureInvariant);
        private static readonly Regex CapabilityPattern = new Regex("\\A[a-z0-9_]{1,32}\\z", RegexOptions.CultureInvariant);

        /// <summary>Parses RAVENSIGHT_PLAYTEST_FRAMES: exactly tcp://127.0.0.1:&lt;port&gt;/&lt;64 lower case hex&gt;.</summary>
        public static bool TryParseEndpoint(string value, out int port, out string nonce)
        {
            port = 0;
            nonce = null;
            if (value == null) return false;
            Match m = EndpointPattern.Match(value);
            if (!m.Success) return false;
            int p;
            if (!int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out p) || p < 1 || p > 65535) return false;
            port = p;
            nonce = m.Groups[2].Value;
            return true;
        }

        /// <summary>Whether the link may start: a desktop player, not switched off, and a well formed endpoint.</summary>
        public static bool ShouldActivate(Func<string, string> env, string platform, bool switchedOff)
        {
            if (switchedOff || platform != "desktop" || env == null) return false;
            int port;
            string nonce;
            return TryParseEndpoint(env(EnvName), out port, out nonce);
        }

        /// <summary>A tagged thing's name as the CLI sends it back: letters, digits, _, . and -, at most 32.</summary>
        public static bool IsName(string value)
        {
            return value != null && NamePattern.IsMatch(value);
        }

        /// <summary>The hello line: the version and the capability words, each [a-z0-9_], none twice, at most 16.</summary>
        public static string HelloLine(IEnumerable<string> capabilities)
        {
            StringBuilder sb = new StringBuilder("RSPT1 hello " + Version.ToString(CultureInfo.InvariantCulture));
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            if (capabilities != null)
            {
                foreach (string c in capabilities)
                {
                    if (c == null || !CapabilityPattern.IsMatch(c) || !seen.Add(c) || seen.Count > 16) continue;
                    sb.Append(' ').Append(c);
                }
            }
            return sb.ToString();
        }

        /// <summary>The game's first handshake line.</summary>
        public static string GameHello(string gameChallenge)
        {
            return "RSPTA hello " + gameChallenge;
        }

        /// <summary>
        /// The game's check of the runner's answer: returns the game's proof line
        /// to send, or null to close without obeying anything.
        /// </summary>
        public static string VerifyRunner(string line, string nonceHex, string gameChallenge)
        {
            if (line == null) return null;
            string[] parts = line.Split(' ');
            if (parts.Length != 4 || parts[0] != "RSPTA" || parts[1] != "proof") return null;
            if (!RavensightPlaytestControl.SameHex(parts[2], RavensightPlaytestControl.Proof(nonceHex, RunnerLabel, gameChallenge))) return null;
            if (!RavensightPlaytestControl.IsHex64(parts[3]) || parts[3] == gameChallenge) return null;
            return "RSPTA proof " + RavensightPlaytestControl.Proof(nonceHex, GameLabel, parts[3]);
        }

        public static string Ok(long seq)
        {
            return "RSPT1 ok " + seq.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>A refusal; the reason is cut to [a-z_], at most 40.</summary>
        public static string Error(long seq, string reason)
        {
            StringBuilder sb = new StringBuilder();
            foreach (char c in reason ?? "")
            {
                if (sb.Length >= 40) break;
                if ((c >= 'a' && c <= 'z') || c == '_') sb.Append(c);
            }
            if (sb.Length == 0) sb.Append("failed");
            return "RSPT1 error " + seq.ToString(CultureInfo.InvariantCulture) + " " + sb;
        }

        public static string FrameHeader(long seq, int width, int height, int bytes)
        {
            return string.Format(CultureInfo.InvariantCulture, "RSPT1 frame {0} {1} {2} {3}", seq, width, height, bytes);
        }

        /// <summary>The names line; names that are not valid are left out, at most 32.</summary>
        public static string Names(long seq, IEnumerable<string> names)
        {
            List<string> kept = new List<string>();
            if (names != null)
            {
                foreach (string n in names)
                {
                    if (kept.Count >= MaxNames) break;
                    if (IsName(n) && !kept.Contains(n)) kept.Add(n);
                }
            }
            StringBuilder sb = new StringBuilder();
            sb.Append("RSPT1 names ").Append(seq.ToString(CultureInfo.InvariantCulture)).Append(' ').Append(kept.Count.ToString(CultureInfo.InvariantCulture));
            foreach (string n in kept) sb.Append(' ').Append(n);
            return sb.ToString();
        }

        /// <summary>The locate answer, metres with Y up, each number with at most 3 decimals.</summary>
        public static string At(long seq, double[] target, double[] camera, double[] forward, double radius)
        {
            StringBuilder sb = new StringBuilder("RSPT1 at " + seq.ToString(CultureInfo.InvariantCulture));
            foreach (double[] v in new[] { target, camera, forward })
            {
                for (int i = 0; i < 3; i++) sb.Append(' ').Append(Num(v[i]));
            }
            sb.Append(' ').Append(Num(Math.Max(0, radius)));
            return sb.ToString();
        }

        private static string Num(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) value = 0;
            value = Math.Max(-999999, Math.Min(999999, value));
            return RavensightView3dWire.Round3(value).ToString("0.###", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// One request line. Kind is null and Reason says why when the line is
        /// malformed; Seq is -1 when even the sequence number could not be read
        /// (the link then closes, as nothing can be answered).
        /// </summary>
        public static RavensightPipeRequest Parse(string line)
        {
            RavensightPipeRequest r = new RavensightPipeRequest { Seq = -1 };
            if (line == null) { r.Reason = "bad_request"; return r; }
            string[] p = line.Split(' ');
            long seq;
            if (p.Length < 2 || !long.TryParse(p[1], NumberStyles.None, CultureInfo.InvariantCulture, out seq) || seq < 1 || seq > 999999999 || p[1].Length > 9)
            {
                r.Reason = "bad_request";
                return r;
            }
            r.Seq = seq;
            int[] n;
            switch (p[0])
            {
                case "frame":
                case "names":
                case "logs":
                    if (p.Length != 2) return Bad(r);
                    r.Kind = p[0];
                    return r;
                case "pointer":
                    if (p.Length != 6 || !Ints(p, 4, 2, 0, MaxPixel, out n)) return Bad(r);
                    if (p[2] != "move" && p[2] != "down" && p[2] != "up") return Bad(r);
                    if (p[3] != "left" && p[3] != "right" && p[3] != "middle") return Bad(r);
                    r.Kind = "pointer"; r.Action = p[2]; r.Button = p[3]; r.X = n[0]; r.Y = n[1];
                    return r;
                case "look":
                    if (p.Length != 4 || !Ints(p, 2, 2, -MaxLook, MaxLook, out n)) return Bad(r);
                    r.Kind = "look"; r.X = n[0]; r.Y = n[1];
                    return r;
                case "wheel":
                    if (p.Length != 5 || !Ints(p, 2, 2, 0, MaxPixel, out n)) return Bad(r);
                    int[] w;
                    if (!Ints(p, 4, 1, -MaxWheel, MaxWheel, out w) || w[0] == 0) return Bad(r);
                    r.Kind = "wheel"; r.X = n[0]; r.Y = n[1]; r.Amount = w[0];
                    return r;
                case "pad":
                    if (p.Length != 7) return Bad(r);
                    int[] b;
                    if (!Ints(p, 2, 1, 0, (1 << 17) - 1, out b) || !Ints(p, 3, 4, -MaxAxis, MaxAxis, out n)) return Bad(r);
                    r.Kind = "pad"; r.Buttons = b[0]; r.Axes = n;
                    return r;
                case "key":
                    if (p.Length != 4 || (p[2] != "down" && p[2] != "up") || RavensightPlaytestKeys.InputSystemKey(p[3]) == null) return Bad(r);
                    r.Kind = "key"; r.Action = p[2]; r.Name = p[3];
                    return r;
                case "text":
                    if (p.Length != 3) return Bad(r);
                    string text = FromHex(p[2]);
                    if (text == null || text.Length == 0 || text.Length > MaxTextChars) return Bad(r);
                    r.Kind = "text"; r.Text = text;
                    return r;
                case "touch":
                    if (p.Length != 6 || (p[3] != "down" && p[3] != "move" && p[3] != "up")) return Bad(r);
                    int[] f;
                    if (!Ints(p, 2, 1, 0, MaxFingers - 1, out f) || !Ints(p, 4, 2, 0, MaxPixel, out n)) return Bad(r);
                    r.Kind = "touch"; r.Finger = f[0]; r.Action = p[3]; r.X = n[0]; r.Y = n[1];
                    return r;
                case "locate":
                    if (p.Length != 3 || !IsName(p[2])) return Bad(r);
                    r.Kind = "locate"; r.Name = p[2];
                    return r;
                default:
                    r.Reason = "unknown_request";
                    return r;
            }
        }

        private static RavensightPipeRequest Bad(RavensightPipeRequest r)
        {
            r.Kind = null;
            r.Reason = "bad_request";
            return r;
        }

        private static bool Ints(string[] parts, int start, int count, int min, int max, out int[] values)
        {
            values = new int[count];
            for (int i = 0; i < count; i++)
            {
                string s = parts[start + i];
                int v;
                if (s.Length == 0 || s.Length > 8 || !int.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out v) || v < min || v > max) return false;
                values[i] = v;
            }
            return true;
        }

        /// <summary>Lower or upper case hex of UTF-8 as a string, or null when it is not.</summary>
        public static string FromHex(string hex)
        {
            if (hex == null || hex.Length == 0 || hex.Length % 2 != 0 || hex.Length > MaxTextChars * 8) return null;
            byte[] bytes = new byte[hex.Length / 2];
            for (int i = 0; i < bytes.Length; i++)
            {
                int hi = HexDigit(hex[i * 2]), lo = HexDigit(hex[i * 2 + 1]);
                if (hi < 0 || lo < 0) return null;
                bytes[i] = (byte)(hi * 16 + lo);
            }
            try { return new UTF8Encoding(false, true).GetString(bytes); }
            catch (ArgumentException) { return null; }
        }

        private static int HexDigit(char c)
        {
            if (c >= '0' && c <= '9') return c - '0';
            if (c >= 'a' && c <= 'f') return c - 'a' + 10;
            if (c >= 'A' && c <= 'F') return c - 'A' + 10;
            return -1;
        }

        /// <summary>
        /// A point of the most recent frame as a screen position the engine
        /// reads (pixels from the bottom left), scaled from the frame's size to
        /// the screen's. Without a frame yet, the frame is the screen.
        /// </summary>
        public static void FrameToScreen(int x, int y, int frameWidth, int frameHeight, int screenWidth, int screenHeight, out float sx, out float sy)
        {
            if (frameWidth < 1 || frameHeight < 1) { frameWidth = screenWidth; frameHeight = screenHeight; }
            double fx = (x + 0.5) * screenWidth / Math.Max(1, frameWidth);
            double fy = (y + 0.5) * screenHeight / Math.Max(1, frameHeight);
            sx = (float)Math.Max(0, Math.Min(screenWidth - 1, fx));
            sy = (float)Math.Max(0, Math.Min(screenHeight - 1, screenHeight - fy));
        }

        /// <summary>
        /// The size a frame is sent at: the screen's, scaled down so its long
        /// edge is at most <paramref name="maxEdge"/>, never up.
        /// </summary>
        public static void FrameSize(int screenWidth, int screenHeight, int maxEdge, out int width, out int height)
        {
            screenWidth = Math.Max(1, screenWidth);
            screenHeight = Math.Max(1, screenHeight);
            int edge = Math.Max(screenWidth, screenHeight);
            if (edge <= maxEdge) { width = screenWidth; height = screenHeight; return; }
            double scale = (double)maxEdge / edge;
            width = Math.Max(1, (int)Math.Round(screenWidth * scale));
            height = Math.Max(1, (int)Math.Round(screenHeight * scale));
        }
    }

    /// <summary>
    /// The errors, exceptions and failed assertions the game logs while the
    /// link runs, kept for the CLI's next <c>logs</c> request: a player's log
    /// carries no stack trace to tell an error from any other line, so the
    /// SDK says which lines were errors. Safe to add from any thread. At most
    /// <see cref="MaxKept"/> are kept (the oldest go first) and each text is
    /// cut to <see cref="MaxChars"/> characters of its first line.
    /// </summary>
    public sealed class RavensightPlaytestLogs
    {
        public const int MaxKept = 64;
        public const int MaxChars = 200;
        public const int MaxLineBytes = 6000;
        private readonly object _gate = new object();
        private readonly Queue<KeyValuePair<string, string>> _kept = new Queue<KeyValuePair<string, string>>();

        /// <summary>One logged entry; level is error, exception or assert, anything else is not kept.</summary>
        public void Add(string level, string text)
        {
            if (level != "error" && level != "exception" && level != "assert") return;
            string first = (text ?? "").Split('\n')[0].Trim();
            if (first.Length == 0) return;
            if (first.Length > MaxChars) first = first.Substring(0, MaxChars);
            lock (_gate)
            {
                if (_kept.Count >= MaxKept) _kept.Dequeue();
                _kept.Enqueue(new KeyValuePair<string, string>(level, first));
            }
        }

        public int Count { get { lock (_gate) return _kept.Count; } }

        /// <summary>The answer to a logs request: as many kept entries, oldest first, as fit in one line.</summary>
        public string Take(long seq)
        {
            List<string> parts = new List<string>();
            int bytes = 40;
            lock (_gate)
            {
                while (_kept.Count > 0 && parts.Count < 99)
                {
                    KeyValuePair<string, string> e = _kept.Peek();
                    string part = e.Key + ":" + Hex(Encoding.UTF8.GetBytes(e.Value));
                    if (bytes + part.Length + 1 > MaxLineBytes) break;
                    _kept.Dequeue();
                    parts.Add(part);
                    bytes += part.Length + 1;
                }
            }
            StringBuilder sb = new StringBuilder("RSPT1 logs " + seq.ToString(CultureInfo.InvariantCulture) + " " + parts.Count.ToString(CultureInfo.InvariantCulture));
            foreach (string p in parts) sb.Append(' ').Append(p);
            return sb.ToString();
        }

        private static string Hex(byte[] bytes)
        {
            StringBuilder sb = new StringBuilder(bytes.Length * 2);
            foreach (byte b in bytes) sb.Append(b.ToString("x2"));
            return sb.ToString();
        }
    }

    /// <summary>One request read from the link.</summary>
    public sealed class RavensightPipeRequest
    {
        public long Seq;
        /// <summary>frame, names, pointer, look, wheel, pad, key, text, touch or locate; null for a malformed line.</summary>
        public string Kind;
        public string Reason;
        public string Action;
        public string Button;
        public string Name;
        public string Text;
        public int X;
        public int Y;
        public int Amount;
        public int Buttons;
        public int Finger;
        public int[] Axes;
    }

    /// <summary>
    /// The CLI's names for keys and gamepad buttons, as the Input System calls
    /// them. Keys are W3C KeyboardEvent.code values; gamepad buttons are the
    /// W3C standard mapping's indexes.
    /// </summary>
    public static class RavensightPlaytestKeys
    {
        private static readonly Dictionary<string, string> Named = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "Enter", "Enter" }, { "Tab", "Tab" }, { "Space", "Space" }, { "Backspace", "Backspace" }, { "Escape", "Escape" },
            { "Delete", "Delete" }, { "Insert", "Insert" }, { "Home", "Home" }, { "End", "End" }, { "PageUp", "PageUp" },
            { "PageDown", "PageDown" }, { "CapsLock", "CapsLock" },
            { "ArrowLeft", "LeftArrow" }, { "ArrowRight", "RightArrow" }, { "ArrowUp", "UpArrow" }, { "ArrowDown", "DownArrow" },
            { "ShiftLeft", "LeftShift" }, { "ShiftRight", "RightShift" }, { "ControlLeft", "LeftCtrl" }, { "ControlRight", "RightCtrl" },
            { "AltLeft", "LeftAlt" }, { "AltRight", "RightAlt" }, { "MetaLeft", "LeftMeta" }, { "MetaRight", "RightMeta" },
            { "Minus", "Minus" }, { "Equal", "Equals" }, { "BracketLeft", "LeftBracket" }, { "BracketRight", "RightBracket" },
            { "Semicolon", "Semicolon" }, { "Quote", "Quote" }, { "Backslash", "Backslash" }, { "Comma", "Comma" },
            { "Period", "Period" }, { "Slash", "Slash" }, { "Backquote", "Backquote" },
            { "NumpadEnter", "NumpadEnter" }, { "NumpadAdd", "NumpadPlus" }, { "NumpadSubtract", "NumpadMinus" },
            { "NumpadMultiply", "NumpadMultiply" }, { "NumpadDivide", "NumpadDivide" }, { "NumpadDecimal", "NumpadPeriod" }
        };

        /// <summary>The Input System Key name for a W3C code, or null for a key this link does not send.</summary>
        public static string InputSystemKey(string code)
        {
            if (code == null) return null;
            string named;
            if (Named.TryGetValue(code, out named)) return named;
            if (code.Length == 4 && code.StartsWith("Key", StringComparison.Ordinal) && code[3] >= 'A' && code[3] <= 'Z') return code.Substring(3);
            if (code.Length == 6 && code.StartsWith("Digit", StringComparison.Ordinal) && code[5] >= '0' && code[5] <= '9') return code;
            if (code.Length == 7 && code.StartsWith("Numpad", StringComparison.Ordinal) && code[6] >= '0' && code[6] <= '9') return code;
            if (code.Length >= 2 && code.Length <= 3 && code[0] == 'F')
            {
                int f;
                if (int.TryParse(code.Substring(1), NumberStyles.None, CultureInfo.InvariantCulture, out f) && f >= 1 && f <= 12 && code.Substring(1) == f.ToString(CultureInfo.InvariantCulture)) return code;
            }
            return null;
        }

        /// <summary>
        /// The W3C standard mapping's button indexes as Input System GamepadButton
        /// values; -1 for the triggers (axes in the Input System) and for Home,
        /// which the Input System's gamepad does not have.
        /// </summary>
        public static readonly int[] StandardToGamepadButton =
        {
            6,  // 0 South (A)
            5,  // 1 East (B)
            7,  // 2 West (X)
            4,  // 3 North (Y)
            10, // 4 LeftShoulder
            11, // 5 RightShoulder
            -1, // 6 LeftTrigger (axis)
            -1, // 7 RightTrigger (axis)
            13, // 8 Select
            12, // 9 Start
            8,  // 10 LeftStick press
            9,  // 11 RightStick press
            0,  // 12 DpadUp
            1,  // 13 DpadDown
            2,  // 14 DpadLeft
            3,  // 15 DpadRight
            -1  // 16 Home: none
        };

        public const int HomeBit = 1 << 16;

        /// <summary>The Input System GamepadState button bits for standard mapping bits, and the two triggers.</summary>
        public static uint GamepadButtons(int standard, out float leftTrigger, out float rightTrigger)
        {
            uint bits = 0;
            for (int i = 0; i < StandardToGamepadButton.Length; i++)
            {
                if ((standard & (1 << i)) == 0 || StandardToGamepadButton[i] < 0) continue;
                bits |= 1u << StandardToGamepadButton[i];
            }
            leftTrigger = (standard & (1 << 6)) != 0 ? 1f : 0f;
            rightTrigger = (standard & (1 << 7)) != 0 ? 1f : 0f;
            return bits;
        }
    }

    /// <summary>
    /// The game's end of the frames link: connects to the CLI on 127.0.0.1,
    /// runs the handshake, then hands requests to the engine layer. Call
    /// <see cref="Tick"/> once a frame on the main thread; it never blocks on
    /// the CLI except to write an answer.
    /// </summary>
    public sealed class RavensightPlaytestLink : IDisposable
    {
        public const int ConnectAttempts = 40;
        public const int ConnectIntervalMs = 250;
        /// <summary>The longest one answer may wait for the CLI to read it before the link closes.</summary>
        public const int SendTimeoutMs = 10000;
        private const int MaxChunk = 65536;

        private readonly int _port;
        private readonly string _nonce;
        private readonly string _helloLine;
        private readonly string _gameChallenge = RavensightPlaytestControl.NewChallenge();
        private readonly List<byte> _buffer = new List<byte>();
        private readonly Queue<RavensightPipeRequest> _queue = new Queue<RavensightPipeRequest>();
        private Socket _socket;
        private Task _connecting;
        private int _attempts;
        private double _nextAttemptMs;
        private double _realNow;
        private bool _helloSent;

        public RavensightPlaytestLink(int port, string nonce, string helloLine)
        {
            _port = port;
            _nonce = nonce;
            _helloLine = helloLine;
        }

        public bool Authenticated { get; private set; }
        public bool Closed { get; private set; }

        /// <summary>Reads what the CLI sent; true while the link is open.</summary>
        public bool Tick(double realMs)
        {
            if (Closed) return false;
            _realNow += realMs;
            try { return Pump(); }
            catch (Exception e) { Close("read: " + e.GetType().Name); return false; }
        }

        /// <summary>The next request, in the order the CLI sent them.</summary>
        public bool TryTake(out RavensightPipeRequest request)
        {
            if (_queue.Count == 0) { request = null; return false; }
            request = _queue.Dequeue();
            return true;
        }

        public void Reply(string line)
        {
            Write(Encoding.ASCII.GetBytes(line + "\n"));
        }

        public void ReplyFrame(long seq, int width, int height, byte[] png)
        {
            Write(Encoding.ASCII.GetBytes(RavensightPlaytestPipe.FrameHeader(seq, width, height, png.Length) + "\n"));
            Write(png);
        }

        private bool Pump()
        {
            if (_socket == null)
            {
                if (_realNow < _nextAttemptMs) return true;
                if (_attempts >= ConnectAttempts) { Close("no CLI to connect to"); return false; }
                _attempts++;
                _nextAttemptMs = _realNow + ConnectIntervalMs;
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
                // Unity's Mono leaves a socket that connected asynchronously non-blocking, and a frame is far larger than
                // the socket's buffer: a non-blocking send then fails with WouldBlock part way through a PNG and the link
                // closes. Answers are written whole, waiting at most SendTimeoutMs for the CLI to read.
                _socket.Blocking = true;
                _socket.SendTimeout = SendTimeoutMs;
            }
            if (!_helloSent)
            {
                _helloSent = true;
                Reply(RavensightPlaytestPipe.GameHello(_gameChallenge));
                if (Closed) return false;
            }
            while (_socket != null && _socket.Poll(0, SelectMode.SelectRead))
            {
                int available = _socket.Available;
                if (available == 0) { Close("the CLI closed the link"); return false; }
                byte[] chunk = new byte[Math.Min(available, MaxChunk)];
                int read = _socket.Receive(chunk);
                if (read <= 0) { Close("the CLI closed the link"); return false; }
                for (int i = 0; i < read; i++) _buffer.Add(chunk[i]);
                if (_buffer.Count > MaxChunk * 4) break;
            }
            while (!Closed)
            {
                int end = _buffer.IndexOf((byte)10);
                if (end == -1)
                {
                    if (_buffer.Count > RavensightPlaytestPipe.MaxLineBytes) { Close("a line too long"); return false; }
                    break;
                }
                if (end > RavensightPlaytestPipe.MaxLineBytes) { Close("a line too long"); return false; }
                string line = Encoding.ASCII.GetString(_buffer.GetRange(0, end).ToArray());
                _buffer.RemoveRange(0, end + 1);
                if (!Authenticated)
                {
                    // The CLI must prove the nonce before anything is obeyed.
                    string proof = RavensightPlaytestPipe.VerifyRunner(line, _nonce, _gameChallenge);
                    if (proof == null) { Close("the CLI did not prove the launch secret"); return false; }
                    Reply(proof);
                    Reply(_helloLine);
                    if (Closed) return false;
                    Authenticated = true;
                    continue;
                }
                RavensightPipeRequest request = RavensightPlaytestPipe.Parse(line);
                if (request.Seq < 0) { Close("an unreadable request"); return false; }
                if (request.Kind == null) { Reply(RavensightPlaytestPipe.Error(request.Seq, request.Reason)); continue; }
                _queue.Enqueue(request);
            }
            return !Closed;
        }

        private void Write(byte[] bytes)
        {
            if (_socket == null || Closed) return;
            try
            {
                int sent = 0;
                while (sent < bytes.Length) sent += _socket.Send(bytes, sent, bytes.Length - sent, SocketFlags.None);
            }
            catch (Exception e) { Close("write: " + e.GetType().Name + (e is SocketException ? " " + ((SocketException)e).SocketErrorCode : "")); }
        }

        /// <summary>Why the link closed, for the game's log; null while it is open.</summary>
        public string CloseReason { get; private set; }

        public void Close()
        {
            Close("closed by the game");
        }

        private void Close(string reason)
        {
            if (Closed) return;
            Closed = true;
            CloseReason = reason;
            _queue.Clear();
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
