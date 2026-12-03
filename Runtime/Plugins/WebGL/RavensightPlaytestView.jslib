// Ravensight playtest 3D view on a web page (pause hook contract section 10).
// Only a page the playtest runner marked (window.__RAVENSIGHT_PLAYTEST__ is
// an object, set before any page script runs) gets the view: the SDK then
// defines window.__ravensightView3d, a non-enumerable function of no
// arguments that answers the encoded view as a plain object, or null. A
// player's page gets nothing. The view is never sent anywhere and never
// logged; only the runner that opened the page reads it.
mergeInto(LibraryManager.library, {
  // 1 when the page is a marked playtest, 0 otherwise. Never throws.
  RavensightWebPlaytestMarked: function () {
    try {
      if (typeof window === 'undefined') return 0;
      var m = window.__RAVENSIGHT_PLAYTEST__;
      return (m !== null && typeof m === 'object') ? 1 : 0;
    } catch (e) {
      return 0;
    }
  },

  // Installs the global once (a closure over a text) and sets its text: the
  // view as JSON, or an empty string for null. Text over 4,096 characters
  // answers null too. Returns 1 when the global holds the text, 0 when the
  // page refused it.
  RavensightWebView3dPublish: function (json) {
    try {
      var g = window.__ravensightView3d;
      if (!(typeof g === 'function' && typeof g.publish === 'function')) {
        var text = null;
        var read = function () {
          if (text === null) return null;
          try { return JSON.parse(text); } catch (e) { return null; }
        };
        Object.defineProperty(read, 'publish', {
          value: function (t) { text = (typeof t === 'string' && t.length > 0 && t.length <= 4096) ? t : null; }
        });
        Object.defineProperty(window, '__ravensightView3d', { value: read, configurable: true, writable: false, enumerable: false });
        g = window.__ravensightView3d;
      }
      g.publish(json ? UTF8ToString(json) : '');
      return 1;
    } catch (e) {
      return 0;
    }
  }
});
