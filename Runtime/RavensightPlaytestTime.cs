using System;
using System.Collections.Generic;
using UnityEngine;

namespace RealitySE
{
    /// <summary>
    /// The playtest pause hook for Unity: lets a Ravensight playtest freeze the
    /// game's clock between the playtester's decisions. It installs itself
    /// after the first scene loads, and only when the playtest runner launched
    /// the game with RAVENSIGHT_PLAYTEST_CONTROL, RAVENSIGHT_PLAYTEST_TOKEN and
    /// RAVENSIGHT_PLAYTEST_RUN_ID set, in a Windows, macOS or Linux player. A
    /// player's build never has those variables; the Editor, web, mobile and
    /// console builds never start it. It sends nothing to Ravensight.
    ///
    /// Default mechanics: pause sets Time.timeScale to 0 and AudioListener.pause;
    /// slow motion sets Time.timeScale and scales Time.fixedDeltaTime with it.
    /// Your own time scale, fixed step and audio state come back when the
    /// runner lets go. A pause always ends: after its timeout without word from
    /// the runner, and at once if the runner goes away, even when
    /// <see cref="OnPlaytestTimeScale"/> refuses the running scale (the runner
    /// is told the handler refused).
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class RavensightPlaytestTime : MonoBehaviour
    {
        /// <summary>Set false (before the first scene loads) to switch the hook off.</summary>
        public static bool Enabled = true;

        /// <summary>
        /// A game with its own clock takes over: called with the scale to run at
        /// (0 means paused), returns true when it applied it. Set before the
        /// first scene loads.
        /// </summary>
        public static Func<float, bool> OnPlaytestTimeScale;

        /// <summary>
        /// With <see cref="OnPlaytestTimeScale"/>: true when nothing driven by
        /// unscaled time moves while paused. The report says so.
        /// </summary>
        public static bool UnscaledTimeStops;

        /// <summary>The running hook, or null in every run without one.</summary>
        public static RavensightPlaytestTime Current { get; private set; }

        private RavensightPlaytestChannel _channel;
        private bool _callback;
        private float _initialFixed;
        private bool _initialAudioPause;

        public bool ConnectedToRunner { get { return _channel != null && _channel.Authenticated && !_channel.Closed; } }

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
            if (Current != null || !RavensightPlaytestControl.ShouldActivate(env, platform, !Enabled)) return;
            int port;
            string nonce;
            if (!RavensightPlaytestControl.TryParse(env("RAVENSIGHT_PLAYTEST_CONTROL"), out port, out nonce)) return;
            GameObject host = new GameObject("RavensightPlaytestTime");
            host.hideFlags = HideFlags.HideInHierarchy;
            DontDestroyOnLoad(host);
            RavensightPlaytestTime hook = host.AddComponent<RavensightPlaytestTime>();
            hook.Begin(port, nonce, env("RAVENSIGHT_PLAYTEST_RUN_ID"));
        }

        private void Begin(int port, string nonce, string runId)
        {
            Current = this;
            _callback = OnPlaytestTimeScale != null;
            _initialFixed = Time.fixedDeltaTime;
            _initialAudioPause = AudioListener.pause;
            double initial = Time.timeScale > 0f ? Time.timeScale : 1.0;
            RavensightTimeCore core = new RavensightTimeCore(initial, Apply);
            // The 3D view (RavensightPlaytestView, contract section 9): offered unless the game switched it off.
            bool view3d = RavensightPlaytestView.Enabled;
            if (view3d) core.ViewProvider = () => RavensightPlaytestView.Read(core);
            RavensightPlaytestChannel channel = null;
            channel = new RavensightPlaytestChannel(port, nonce, core, () =>
            {
                Dictionary<string, object> mode = RavensightPlaytestControl.HelloMode(true, _callback, UnscaledTimeStops);
                Dictionary<string, object> p = channel.HelloParams(runId, mode);
                p["capabilities"] = RavensightView3dWire.Capabilities(mode, view3d);
                p["sdk"] = "unity";
                p["sdk_version"] = RavensightClient.SdkVersion;
                p["engine"] = "Unity " + Application.unityVersion;
                return new Dictionary<string, object> { { "jsonrpc", "2.0" }, { "id", 0 }, { "method", "hello" }, { "params", p } };
            });
            _channel = channel;
        }

        private bool Apply(double scale)
        {
            if (_callback)
            {
                Func<float, bool> handler = OnPlaytestTimeScale;
                return handler != null && handler((float)scale);
            }
            Time.timeScale = (float)scale;
            AudioListener.pause = scale <= 0.0 || _initialAudioPause;
            if (scale > 0.0) Time.fixedDeltaTime = (float)(_initialFixed * scale / _channel.Core.InitialScale);
            return true;
        }

        private void Update()
        {
            if (_channel == null || _channel.Closed) return;
            // Engine mode: deltaTime is already scaled by Time.timeScale. With the
            // game's own handler the core works game time out from its scale.
            RavensightPlaytestView.Sample();
            double real = Time.unscaledDeltaTime * 1000.0;
            if (_callback) _channel.Tick(real, null);
            else _channel.Tick(real, Time.deltaTime * 1000.0);
        }

        private void OnDestroy()
        {
            if (_channel != null) _channel.Dispose();
            if (!_callback)
            {
                Time.fixedDeltaTime = _initialFixed;
                AudioListener.pause = _initialAudioPause;
            }
            if (Current == this) Current = null;
        }
    }
}
