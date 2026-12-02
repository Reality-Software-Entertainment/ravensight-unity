using System;
using System.Collections.Generic;

namespace RealitySE
{
    /// <summary>
    /// The 3D view on a web page (PAUSE_HOOK_CONTRACT.md section 10; vectors
    /// web.publish). On a page the playtest runner marked, the SDK publishes
    /// <c>window.__ravensightView3d</c>: a function of no arguments that
    /// answers the view the pause hook would answer for <c>state
    /// {view3d:true}</c>, or null. A player's page, with no marker, gets
    /// nothing. The view is never sent anywhere and never logged. Engine free:
    /// the WebGL layer gives it the page and calls <see cref="Frame"/> once a
    /// frame.
    /// </summary>
    public sealed class RavensightWebView3d
    {
        /// <summary>The page global the SDK publishes.</summary>
        public const string Global = "__ravensightView3d";

        /// <summary>The page global the runner sets before any page script runs.</summary>
        public const string Marker = "__RAVENSIGHT_PLAYTEST__";

        private readonly Func<bool> _offered;
        private readonly Func<RavensightView3d> _provider;
        private readonly Func<string, bool> _publish;
        private bool _published;
        private string _sent = "";

        /// <param name="offered">Whether the game offers a view right now (the switch and the provider).</param>
        /// <param name="provider">Reads the view; null or a throw answers null.</param>
        /// <param name="publish">Installs the global once and sets its text ("" for null); false when the page refused.</param>
        public RavensightWebView3d(Func<bool> offered, Func<RavensightView3d> provider, Func<string, bool> publish)
        {
            _offered = offered;
            _provider = provider;
            _publish = publish;
        }

        /// <summary>Whether the global has been published on the page.</summary>
        public bool Published { get { return _published; } }

        /// <summary>
        /// Whether a page's marker value (as parsed JSON) marks it as a
        /// playtest: a JavaScript object, so a JSON object or array. Null, a
        /// string, a number, a boolean or no marker at all is not a playtest.
        /// The page is asked the same in Plugins/WebGL/RavensightPlaytestView.jslib.
        /// </summary>
        public static bool IsMarker(object value)
        {
            return value is Dictionary<string, object> || value is List<object>;
        }

        /// <summary>
        /// The text the global answers for a provider: the view encoded by
        /// view3d.encode as JSON, or "" (the global answers null) when the
        /// provider is missing, returns null, throws or gives a view that
        /// cannot be sent. At most 4,096 bytes.
        /// </summary>
        public static string Text(Func<RavensightView3d> provider)
        {
            if (provider == null) return "";
            Dictionary<string, object> view = RavensightView3dWire.Answer(provider);
            return view == null ? "" : RavensightJson.Write(view);
        }

        /// <summary>
        /// Once a frame on a marked page: publishes the view when its text
        /// changed. Nothing is published until the game offers a view; a view
        /// switched off after it was published answers null.
        /// </summary>
        public void Frame()
        {
            bool offered;
            try { offered = _offered == null || _offered(); }
            catch (Exception) { offered = false; }
            if (!offered && !_published) return;
            string text = offered ? Text(_provider) : "";
            if (_published && text == _sent) return;
            bool ok;
            try { ok = _publish != null && _publish(text); }
            catch (Exception) { ok = false; }
            if (!ok) return;
            _published = true;
            _sent = text;
        }
    }
}
