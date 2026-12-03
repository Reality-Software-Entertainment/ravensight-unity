using UnityEngine;

namespace RealitySE
{
    /// <summary>
    /// The playtest 3D view on a web page (PAUSE_HOOK_CONTRACT.md section 10).
    /// In a WebGL build on a page the Ravensight playtest runner marked
    /// (<c>window.__RAVENSIGHT_PLAYTEST__</c> is an object), the SDK publishes
    /// <c>window.__ravensightView3d</c>: a function that answers the same view
    /// the pause hook answers on desktop (<see cref="RavensightPlaytestView"/>:
    /// the engine read, or the game's <see cref="RavensightPlaytestView.Provider"/>),
    /// refreshed every frame, also while <c>Time.timeScale</c> is 0.
    /// <see cref="RavensightPlaytestView.Enabled"/> false publishes nothing. A
    /// player's page has no marker and gets nothing; the Editor and every other
    /// platform never start it. The view is never sent and never logged.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class RavensightPlaytestWebView : MonoBehaviour
    {
#if UNITY_WEBGL && !UNITY_EDITOR
        /// <summary>Plugins/WebGL/RavensightPlaytestView.jslib: 1 on a marked playtest page.</summary>
        [System.Runtime.InteropServices.DllImport("__Internal")]
        private static extern int RavensightWebPlaytestMarked();

        /// <summary>Plugins/WebGL/RavensightPlaytestView.jslib: installs the global once and sets its text.</summary>
        [System.Runtime.InteropServices.DllImport("__Internal")]
        private static extern int RavensightWebView3dPublish(string json);
#endif

        private RavensightWebView3d _page = null;

        [UnityEngine.Scripting.Preserve]
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            bool marked;
            try { marked = RavensightWebPlaytestMarked() == 1; }
            catch (System.Exception) { marked = false; }
            if (!marked) return;
            GameObject host = new GameObject("RavensightPlaytestWebView");
            host.hideFlags = HideFlags.HideInHierarchy;
            DontDestroyOnLoad(host);
            RavensightPlaytestWebView view = host.AddComponent<RavensightPlaytestWebView>();
            view._page = new RavensightWebView3d(
                () => RavensightPlaytestView.Enabled,
                () =>
                {
                    RavensightPlaytestView.Sample();
                    return RavensightPlaytestView.Read(null);
                },
                text => RavensightWebView3dPublish(text) == 1);
#endif
        }

        // LateUpdate runs every frame whatever Time.timeScale is, after the game moved things.
        private void LateUpdate()
        {
            if (_page != null) _page.Frame();
        }
    }
}
