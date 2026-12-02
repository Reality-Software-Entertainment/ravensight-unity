using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace RealitySE
{
    /// <summary>
    /// The game's side of the input a local Ravensight playtest sends, as the
    /// game's own devices. The SDK's Input System part
    /// (RealitySE.Ravensight.Playtest.InputSystem, compiled only when the
    /// project has the Input System package) installs one; a game on the old
    /// Input Manager has none, because that has no way to take input that did
    /// not come from the operating system.
    /// </summary>
    public interface IRavensightPlaytestInput
    {
        /// <summary>Called once, when the playtest link starts; false when this backend cannot run.</summary>
        bool Start();
        /// <summary>The mouse at a screen position (pixels from the bottom left); button 0 left, 1 right, 2 middle; down null to leave it.</summary>
        void Pointer(Vector2 screen, int button, bool? down);
        /// <summary>The mouse moved by an amount (right and up positive), as mouse look reads it.</summary>
        void Look(Vector2 delta);
        /// <summary>The vertical wheel at a screen position, in notches, up positive.</summary>
        void Wheel(Vector2 screen, float notches);
        /// <summary>A key, by the Input System's Key name, held or let go.</summary>
        bool Key(string inputSystemKey, bool down);
        /// <summary>Typed characters.</summary>
        void Text(string text);
        /// <summary>The gamepad's whole state: Input System button bits, sticks Y up, triggers 0 to 1.</summary>
        void Pad(uint buttons, Vector2 left, Vector2 right, float leftTrigger, float rightTrigger);
        /// <summary>One finger of a touch screen: phase 0 began, 1 moved, 2 ended.</summary>
        void Touch(int finger, Vector2 screen, int phase);
        /// <summary>Called when the link ends: let go of everything and remove the devices.</summary>
        void Stop();
    }

    /// <summary>
    /// The playtest frames link for Unity (RavensightPlaytestPipe.cs): a local
    /// Ravensight playtest sees the game's own rendered frames and sends it
    /// mouse, keyboard, gamepad and touch input as the game's own Input System
    /// devices, so the CLI needs no screen recording permission and never
    /// moves the player's own pointer. It installs itself after the first
    /// scene loads, only in a desktop player launched by the playtest CLI with
    /// RAVENSIGHT_PLAYTEST_FRAMES set. A player's build never has it; the
    /// Editor, web, mobile and console builds never start it. It sends nothing
    /// to Ravensight and writes no file.
    ///
    /// While it runs the game keeps running when its window is not in front
    /// (<c>Application.runInBackground</c>), so a playtest can play it beside
    /// the terminal; the Input System part also keeps its devices on when the
    /// window loses focus. Both come back when the link ends.
    ///
    /// The playtester can aim at a tagged thing: the tag of any active object,
    /// except Untagged, EditorOnly, MainCamera and Player, is a name it can
    /// turn the view onto. Set <see cref="Targets"/> to name other things.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class RavensightPlaytestFrames : MonoBehaviour
    {
        /// <summary>Set false (before the first scene loads) to switch the link off.</summary>
        public static bool Enabled = true;

        /// <summary>The longest edge a frame is sent at; a larger screen is scaled down.</summary>
        public static int MaxFrameEdge = 1920;

        /// <summary>The most bytes one frame may be.</summary>
        public const int MaxFrameBytes = 32 * 1024 * 1024;

        /// <summary>The most objects read to list or find tagged things.</summary>
        public const int MaxTargetObjects = 4096;

        /// <summary>
        /// The things the playtester may aim at, by name, and where each is, for
        /// a game whose targets are not tagged. Unset, tags are used.
        /// </summary>
        public static Func<IEnumerable<KeyValuePair<string, Bounds>>> Targets;

        /// <summary>Installed by the SDK's Input System part when the project has the Input System package.</summary>
        public static IRavensightPlaytestInput InputBackend;

        /// <summary>The running link, or null in every run without one.</summary>
        public static RavensightPlaytestFrames Current { get; private set; }

        private static readonly HashSet<string> SkippedTags = new HashSet<string>(StringComparer.Ordinal) { "Untagged", "EditorOnly", "MainCamera", "Player" };

        private RavensightPlaytestLink _link;
        private IRavensightPlaytestInput _input;
        private readonly Queue<long> _frames = new Queue<long>();
        private bool _capturing;
        private int _frameWidth;
        private int _frameHeight;
        private bool _initialRunInBackground;
        private readonly RavensightPlaytestLogs _logs = new RavensightPlaytestLogs();

        /// <summary>The input systems the game's player settings turn on, as the hello names them.</summary>
        public static string[] InputSystems()
        {
            List<string> on = new List<string>();
#if ENABLE_INPUT_SYSTEM
            on.Add("input_new");
#endif
#if ENABLE_LEGACY_INPUT_MANAGER
            on.Add("input_legacy");
#endif
            return on.ToArray();
        }

        [UnityEngine.Scripting.Preserve]
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
#if UNITY_STANDALONE && !UNITY_EDITOR
            const string platform = "desktop";
#else
            const string platform = "other";
#endif
            Func<string, string> env = name =>
            {
                try { return Environment.GetEnvironmentVariable(name); }
                catch (Exception) { return null; }
            };
            if (Current != null || !RavensightPlaytestPipe.ShouldActivate(env, platform, !Enabled)) return;
            int port;
            string nonce;
            if (!RavensightPlaytestPipe.TryParseEndpoint(env(RavensightPlaytestPipe.EnvName), out port, out nonce)) return;
            GameObject host = new GameObject("RavensightPlaytestFrames");
            host.hideFlags = HideFlags.HideInHierarchy;
            DontDestroyOnLoad(host);
            host.AddComponent<RavensightPlaytestFrames>().Begin(port, nonce);
        }

        private void Begin(int port, string nonce)
        {
            Current = this;
            _initialRunInBackground = Application.runInBackground;
            Application.runInBackground = true;
            List<string> caps = new List<string> { "frames", "names", "locate", "logs" };
            Application.logMessageReceivedThreaded += OnLog;
            IRavensightPlaytestInput backend = InputBackend;
            bool started = false;
            try { started = backend != null && backend.Start(); }
            catch (Exception) { started = false; }
            if (started)
            {
                _input = backend;
                caps.AddRange(new[] { "pointer", "look", "wheel", "pad", "keys", "text", "touch" });
            }
            caps.AddRange(InputSystems());
            _link = new RavensightPlaytestLink(port, nonce, RavensightPlaytestPipe.HelloLine(caps));
        }

        private void Update()
        {
            if (_link == null) return;
            if (!_link.Tick(Time.unscaledDeltaTime * 1000.0))
            {
                Debug.Log("[Ravensight] playtest frames link ended: " + (_link.CloseReason ?? "closed"));
                End();
                return;
            }
            RavensightPipeRequest request;
            while (_link != null && _link.TryTake(out request))
            {
                string answer;
                try { answer = Handle(request); }
                catch (Exception) { answer = RavensightPlaytestPipe.Error(request.Seq, "failed"); }
                if (answer != null && _link != null) _link.Reply(answer);
            }
            if (_link != null && _link.Closed)
            {
                Debug.Log("[Ravensight] playtest frames link ended: " + (_link.CloseReason ?? "closed"));
                End();
                return;
            }
            if (_frames.Count > 0 && !_capturing) StartCoroutine(Capture());
        }

        /// <summary>One request: the line to answer, or null when a frame answers later.</summary>
        private string Handle(RavensightPipeRequest r)
        {
            switch (r.Kind)
            {
                case "frame":
                    _frames.Enqueue(r.Seq);
                    return null;
                case "names":
                    return RavensightPlaytestPipe.Names(r.Seq, TargetNames());
                case "locate":
                    return Locate(r.Seq, r.Name);
                case "logs":
                    return _logs.Take(r.Seq);
            }
            if (_input == null) return RavensightPlaytestPipe.Error(r.Seq, "no_input_system");
            float sx, sy;
            switch (r.Kind)
            {
                case "pointer":
                    RavensightPlaytestPipe.FrameToScreen(r.X, r.Y, _frameWidth, _frameHeight, Screen.width, Screen.height, out sx, out sy);
                    int button = r.Button == "right" ? 1 : r.Button == "middle" ? 2 : 0;
                    _input.Pointer(new Vector2(sx, sy), button, r.Action == "move" ? (bool?)null : r.Action == "down");
                    break;
                case "look":
                    // The wire's down is positive; the Input System's up is.
                    _input.Look(new Vector2(r.X, -r.Y));
                    break;
                case "wheel":
                    RavensightPlaytestPipe.FrameToScreen(r.X, r.Y, _frameWidth, _frameHeight, Screen.width, Screen.height, out sx, out sy);
                    _input.Wheel(new Vector2(sx, sy), r.Amount / 1000f);
                    break;
                case "pad":
                    if ((r.Buttons & RavensightPlaytestKeys.HomeBit) != 0) return RavensightPlaytestPipe.Error(r.Seq, "no_home_button");
                    float lt, rt;
                    uint bits = RavensightPlaytestKeys.GamepadButtons(r.Buttons, out lt, out rt);
                    _input.Pad(bits, new Vector2(r.Axes[0], r.Axes[1]) / 1000f, new Vector2(r.Axes[2], r.Axes[3]) / 1000f, lt, rt);
                    break;
                case "key":
                    if (!_input.Key(RavensightPlaytestKeys.InputSystemKey(r.Name), r.Action == "down")) return RavensightPlaytestPipe.Error(r.Seq, "unknown_key");
                    break;
                case "text":
                    _input.Text(r.Text);
                    break;
                case "touch":
                    RavensightPlaytestPipe.FrameToScreen(r.X, r.Y, _frameWidth, _frameHeight, Screen.width, Screen.height, out sx, out sy);
                    _input.Touch(r.Finger, new Vector2(sx, sy), r.Action == "down" ? 0 : r.Action == "move" ? 1 : 2);
                    break;
                default:
                    return RavensightPlaytestPipe.Error(r.Seq, "unknown_request");
            }
            return RavensightPlaytestPipe.Ok(r.Seq);
        }

        /// <summary>Frames are read once the frame has been drawn, UI included.</summary>
        private IEnumerator Capture()
        {
            _capturing = true;
            yield return new WaitForEndOfFrame();
            try
            {
                while (_frames.Count > 0 && _link != null)
                {
                    long seq = _frames.Dequeue();
                    int width, height;
                    byte[] png = Png(out width, out height);
                    if (png == null) _link.Reply(RavensightPlaytestPipe.Error(seq, "no_frame"));
                    else if (png.Length > MaxFrameBytes) _link.Reply(RavensightPlaytestPipe.Error(seq, "too_large"));
                    else
                    {
                        _frameWidth = width;
                        _frameHeight = height;
                        _link.ReplyFrame(seq, width, height, png);
                        if (_link.Closed) Debug.Log("[Ravensight] playtest frames link ended: " + _link.CloseReason);
                    }
                }
            }
            finally { _capturing = false; }
        }

        private static byte[] Png(out int width, out int height)
        {
            width = height = 0;
            Texture2D shot = ScreenCapture.CaptureScreenshotAsTexture();
            if (shot == null) return null;
            Texture2D scaled = null;
            RenderTexture rt = null;
            RenderTexture previous = RenderTexture.active;
            try
            {
                RavensightPlaytestPipe.FrameSize(shot.width, shot.height, Math.Max(64, MaxFrameEdge), out width, out height);
                if (width == shot.width && height == shot.height) return ImageConversion.EncodeToPNG(shot);
                rt = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32);
                Graphics.Blit(shot, rt);
                RenderTexture.active = rt;
                scaled = new Texture2D(width, height, TextureFormat.RGB24, false);
                scaled.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                scaled.Apply(false);
                return ImageConversion.EncodeToPNG(scaled);
            }
            finally
            {
                RenderTexture.active = previous;
                if (rt != null) RenderTexture.ReleaseTemporary(rt);
                if (scaled != null) Destroy(scaled);
                Destroy(shot);
            }
        }

        private static IEnumerable<GameObject> Tagged()
        {
#if UNITY_2022_2_OR_NEWER
            Transform[] all = FindObjectsByType<Transform>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
#else
            Transform[] all = FindObjectsOfType<Transform>();
#endif
            int seen = 0;
            foreach (Transform t in all)
            {
                if (++seen > MaxTargetObjects) yield break;
                if (t == null || SkippedTags.Contains(t.tag) || !RavensightPlaytestPipe.IsName(t.tag)) continue;
                yield return t.gameObject;
            }
        }

        private static List<string> TargetNames()
        {
            List<string> names = new List<string>();
            Func<IEnumerable<KeyValuePair<string, Bounds>>> targets = Targets;
            if (targets != null)
            {
                foreach (KeyValuePair<string, Bounds> kv in targets()) if (!names.Contains(kv.Key)) names.Add(kv.Key);
                return names;
            }
            foreach (GameObject go in Tagged()) if (!names.Contains(go.tag)) names.Add(go.tag);
            names.Sort(StringComparer.Ordinal);
            return names;
        }

        /// <summary>Where the named thing nearest the camera is, and where the camera is and faces.</summary>
        private static string Locate(long seq, string name)
        {
            Camera cam = Camera.main;
            if (cam == null) return RavensightPlaytestPipe.Error(seq, "no_camera");
            Vector3 eye = cam.transform.position;
            bool found = false;
            Bounds best = new Bounds();
            float bestDistance = float.MaxValue;
            Func<IEnumerable<KeyValuePair<string, Bounds>>> targets = Targets;
            if (targets != null)
            {
                foreach (KeyValuePair<string, Bounds> kv in targets())
                {
                    if (kv.Key != name) continue;
                    float d = (kv.Value.center - eye).sqrMagnitude;
                    if (d < bestDistance) { bestDistance = d; best = kv.Value; found = true; }
                }
            }
            else
            {
                foreach (GameObject go in Tagged())
                {
                    if (go.tag != name) continue;
                    Bounds b = BoundsOf(go);
                    float d = (b.center - eye).sqrMagnitude;
                    if (d < bestDistance) { bestDistance = d; best = b; found = true; }
                }
            }
            if (!found) return RavensightPlaytestPipe.Error(seq, "not_found");
            Vector3 f = cam.transform.forward;
            float radius = Mathf.Min(best.extents.x, Mathf.Min(best.extents.y, best.extents.z));
            return RavensightPlaytestPipe.At(seq, V(best.center), V(eye), V(f), radius);
        }

        private static Bounds BoundsOf(GameObject go)
        {
            Renderer r = go.GetComponentInChildren<Renderer>();
            if (r != null) return r.bounds;
            Collider c = go.GetComponentInChildren<Collider>();
            if (c != null) return c.bounds;
            return new Bounds(go.transform.position, Vector3.zero);
        }

        private static double[] V(Vector3 v)
        {
            return new double[] { v.x, v.y, v.z };
        }

        /// <summary>Every error, exception and failed assertion the game logs, kept for the CLI's next logs request.</summary>
        private void OnLog(string condition, string stackTrace, LogType type)
        {
            if (condition != null && condition.StartsWith("[Ravensight] playtest frames link", StringComparison.Ordinal)) return;
            _logs.Add(type == LogType.Exception ? "exception" : type == LogType.Assert ? "assert" : type == LogType.Error ? "error" : null, condition);
        }

        private void End()
        {
            Application.logMessageReceivedThreaded -= OnLog;
            if (_input != null)
            {
                try { _input.Stop(); } catch (Exception) { }
                _input = null;
            }
            if (_link != null) { _link.Dispose(); _link = null; }
            _frames.Clear();
            Application.runInBackground = _initialRunInBackground;
        }

        private void OnDestroy()
        {
            End();
            if (Current == this) Current = null;
        }
    }
}
