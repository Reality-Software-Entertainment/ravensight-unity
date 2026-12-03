using System;
using System.Collections.Generic;
using Xunit;

namespace RealitySE.Tests
{
    /// <summary>
    /// The 3D view on a web page (PAUSE_HOOK_CONTRACT.md section 10), from the
    /// web section of pause-hook-vectors.json.
    /// </summary>
    public class WebView3dTests
    {
        private static Dictionary<string, object> Section()
        {
            string path = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(ThisFile()), "pause-hook-vectors.json");
            return RavensightJson.AsObject(RavensightJson.AsObject(RavensightJson.Parse(System.IO.File.ReadAllText(path)))["web"]);
        }

        private static string ThisFile([System.Runtime.CompilerServices.CallerFilePath] string path = "")
        {
            return path;
        }

        /// <summary>A page: the global's text, as the jslib keeps it, and whether it was installed.</summary>
        private sealed class FakePage
        {
            public bool Installed;
            public string Text;
            public int Writes;
            public bool Refuse;

            public bool Publish(string text)
            {
                if (Refuse) return false;
                Installed = true;
                // The jslib's rule: empty, or over 4,096 characters, answers null.
                Text = text.Length > 0 && text.Length <= 4096 ? text : null;
                Writes++;
                return true;
            }

            public object Call()
            {
                return Text == null ? null : RavensightJson.Parse(Text);
            }
        }

        private static Func<RavensightView3d> ProviderOf(string kind, object raw)
        {
            if (kind == "view") return () => View3dTests.ViewOf(raw);
            if (kind == "no_view") return () => null;
            if (kind == "throws") return () => { throw new InvalidOperationException("the game failed"); };
            return null;
        }

        [Fact]
        public void Names()
        {
            Dictionary<string, object> s = Section();
            Assert.Equal(RavensightWebView3d.Global, (string)s["global"]);
            Assert.Equal(RavensightWebView3d.Marker, (string)s["marker"]);
        }

        [Fact]
        public void PublishVectors()
        {
            int rows = 0;
            foreach (object o in RavensightJson.GetArray(Section(), "publish"))
            {
                Dictionary<string, object> v = RavensightJson.AsObject(o);
                string name = (string)v["name"];
                Dictionary<string, object> expect = RavensightJson.AsObject(v["expect"]);
                bool marked = v.ContainsKey("marker") && RavensightWebView3d.IsMarker(v["marker"]);
                // "none": in Unity the engine read is on by default, so no view means the view is switched off.
                Func<RavensightView3d> provider = ProviderOf((string)v["provider"], v.ContainsKey("view") ? v["view"] : null);
                FakePage page = new FakePage();
                if (marked)
                {
                    RavensightWebView3d web = new RavensightWebView3d(() => provider != null, provider, page.Publish);
                    web.Frame();
                    web.Frame();
                    Assert.Equal(page.Installed, web.Published);
                }
                Assert.True((bool)expect["published"] == page.Installed, name + ": published");
                if (page.Installed) View3dTests.Near(page.Call(), expect["view3d"], name);
                rows++;
            }
            Assert.True(rows >= 12);
        }

        [Fact]
        public void TheTextIsTheStateAnswer()
        {
            RavensightView3d view = new RavensightView3d
            {
                Camera = new RavensightCamera3d { Position = new double[] { 1, 2, 3 }, Forward = new double[] { 0, 0, -2 }, Up = new double[] { 0, 1, 0 } }
            };
            Assert.Equal(RavensightJson.Write(RavensightView3dWire.Answer(() => view)), RavensightWebView3d.Text(() => view));
            Assert.Equal("", RavensightWebView3d.Text(null));
            Assert.Equal("", RavensightWebView3d.Text(() => null));
            Assert.Equal("", RavensightWebView3d.Text(() => { throw new InvalidOperationException(); }));
        }

        [Fact]
        public void PublishesOnlyWhenTheTextChanges()
        {
            double z = 4;
            FakePage page = new FakePage();
            RavensightWebView3d web = new RavensightWebView3d(() => true, () => new RavensightView3d
            {
                Camera = new RavensightCamera3d { Position = new double[] { 0, 1, z }, Forward = new double[] { 0, 0, -1 }, Up = new double[] { 0, 1, 0 } }
            }, page.Publish);
            web.Frame();
            web.Frame();
            Assert.Equal(1, page.Writes);
            z = 3;
            web.Frame();
            Assert.Equal(2, page.Writes);
            Assert.Contains("[0,1,3]", page.Text);
        }

        [Fact]
        public void NothingUntilOfferedAndNullWhenSwitchedOff()
        {
            bool on = false;
            FakePage page = new FakePage();
            RavensightView3d view = new RavensightView3d
            {
                Camera = new RavensightCamera3d { Position = new double[] { 0, 1, 0 }, Forward = new double[] { 0, 0, -1 }, Up = new double[] { 0, 1, 0 } }
            };
            RavensightWebView3d web = new RavensightWebView3d(() => on, () => view, page.Publish);
            web.Frame();
            Assert.False(page.Installed);
            on = true;
            web.Frame();
            Assert.NotNull(page.Call());
            on = false;
            web.Frame();
            Assert.True(page.Installed);
            Assert.Null(page.Call());
        }

        [Fact]
        public void ARefusedPageIsTriedAgain()
        {
            FakePage page = new FakePage { Refuse = true };
            RavensightWebView3d web = new RavensightWebView3d(() => true, () => null, page.Publish);
            web.Frame();
            Assert.False(web.Published);
            page.Refuse = false;
            web.Frame();
            Assert.True(web.Published);
            Assert.Null(page.Call());
            RavensightWebView3d throwing = new RavensightWebView3d(() => { throw new InvalidOperationException(); }, () => null, t => { throw new InvalidOperationException(); });
            throwing.Frame();
            Assert.False(throwing.Published);
        }

        [Fact]
        public void OnlyAnObjectMarks()
        {
            Assert.True(RavensightWebView3d.IsMarker(RavensightJson.Parse("{}")));
            Assert.True(RavensightWebView3d.IsMarker(RavensightJson.Parse("[]")));
            foreach (string s in new[] { "null", "true", "false", "0", "1", "\"playtest\"", "\"\"" })
            {
                Assert.False(RavensightWebView3d.IsMarker(RavensightJson.Parse(s)), s);
            }
        }
    }
}
