using System;
using System.Collections.Generic;
using Xunit;

namespace RealitySE.Tests
{
    /// <summary>
    /// The 3D view on the pause hook (PAUSE_HOOK_CONTRACT.md section 9), from the
    /// view3d section of pause-hook-vectors.json.
    /// </summary>
    public class View3dTests
    {
        private static Dictionary<string, object> Section()
        {
            string path = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(ThisFile()), "pause-hook-vectors.json");
            return RavensightJson.AsObject(RavensightJson.AsObject(RavensightJson.Parse(System.IO.File.ReadAllText(path)))["view3d"]);
        }

        private static string ThisFile([System.Runtime.CompilerServices.CallerFilePath] string path = "")
        {
            return path;
        }

        private static double Num(object v)
        {
            if (v is string)
            {
                string s = (string)v;
                if (s == "NaN") return double.NaN;
                if (s == "Infinity") return double.PositiveInfinity;
                if (s == "-Infinity") return double.NegativeInfinity;
            }
            return Convert.ToDouble(v);
        }

        private static double[] Vec(Dictionary<string, object> o, string key)
        {
            if (!o.ContainsKey(key) || !(o[key] is List<object>)) return null;
            List<object> l = (List<object>)o[key];
            double[] v = new double[l.Count];
            for (int i = 0; i < l.Count; i++) v[i] = Num(l[i]);
            return v;
        }

        private static bool Flag(Dictionary<string, object> o, string key)
        {
            return o.ContainsKey(key) && o[key] is bool && (bool)o[key];
        }

        /// <summary>A vectors view (the wire's keys) as the SDK's view type.</summary>
        internal static RavensightView3d ViewOf(object raw)
        {
            Dictionary<string, object> o = raw as Dictionary<string, object>;
            if (o == null) return null;
            RavensightView3d v = new RavensightView3d { GamePaused = Flag(o, "game_paused") };
            Dictionary<string, object> c = o.ContainsKey("camera") ? o["camera"] as Dictionary<string, object> : null;
            if (c != null)
                v.Camera = new RavensightCamera3d
                {
                    Position = Vec(c, "position"), Forward = Vec(c, "forward"), Up = Vec(c, "up"), Obstructed = Flag(c, "obstructed"),
                    ObstructedBy = c.ContainsKey("obstructed_by") ? c["obstructed_by"] as string : null
                };
            Dictionary<string, object> p = o.ContainsKey("player") ? o["player"] as Dictionary<string, object> : null;
            if (p != null)
                v.Player = new RavensightBody3d
                {
                    Name = p.ContainsKey("name") ? p["name"] as string : null, Position = Vec(p, "position"), Velocity = Vec(p, "velocity"),
                    Grounded = Flag(p, "grounded"), AgainstWall = Flag(p, "against_wall")
                };
            Dictionary<string, object> w = o.ContainsKey("world") ? o["world"] as Dictionary<string, object> : null;
            if (w != null) v.World = new RavensightBounds3d { Min = Vec(w, "min"), Max = Vec(w, "max") };
            return v;
        }

        /// <summary>Numbers within 0.001, objects with exactly the same keys, everything else equal.</summary>
        internal static void Near(object actual, object expected, string label)
        {
            if (expected == null) { Assert.True(actual == null, label + ": want null, got " + RavensightJson.Write(actual)); return; }
            if (expected is double || expected is long || expected is int)
            {
                Assert.True(actual is double || actual is long || actual is int, label + ": not a number");
                Assert.True(Math.Abs(Convert.ToDouble(actual) - Convert.ToDouble(expected)) < 0.001, label + ": " + actual + " is not " + expected);
                return;
            }
            List<object> el = expected as List<object>;
            if (el != null)
            {
                List<object> al = actual as List<object>;
                Assert.True(al != null && al.Count == el.Count, label + ": length");
                for (int i = 0; i < el.Count; i++) Near(al[i], el[i], label + "[" + i + "]");
                return;
            }
            Dictionary<string, object> eo = expected as Dictionary<string, object>;
            if (eo != null)
            {
                Dictionary<string, object> ao = actual as Dictionary<string, object>;
                Assert.True(ao != null, label + ": not an object");
                Assert.True(ao.Count == eo.Count, label + ": keys " + string.Join(",", ao.Keys) + " want " + string.Join(",", eo.Keys));
                foreach (KeyValuePair<string, object> kv in eo)
                {
                    Assert.True(ao.ContainsKey(kv.Key), label + ": missing " + kv.Key);
                    Near(ao[kv.Key], kv.Value, label + "." + kv.Key);
                }
                return;
            }
            Assert.True(Equals(actual, expected), label + ": " + actual + " is not " + expected);
        }

        [Fact]
        public void Limits()
        {
            Dictionary<string, object> l = RavensightJson.AsObject(Section()["limits"]);
            Assert.Equal(RavensightView3dWire.MaxBytes, Convert.ToInt32(l["max_bytes"]));
            Assert.Equal(RavensightView3dWire.MaxNameChars, Convert.ToInt32(l["max_name_chars"]));
            Assert.Equal(RavensightView3dWire.MaxAbs, Convert.ToDouble(l["max_abs"]));
            Assert.Equal(RavensightView3dWire.MinDirection, Convert.ToDouble(l["min_direction_length"]));
        }

        [Fact]
        public void EncodeVectors()
        {
            int rows = 0;
            foreach (object o in RavensightJson.GetArray(Section(), "encode"))
            {
                Dictionary<string, object> v = RavensightJson.AsObject(o);
                Near(RavensightView3dWire.Encode(ViewOf(v["view"])), v["expect"], (string)v["name"]);
                rows++;
            }
            Assert.True(rows >= 20);
        }

        [Fact]
        public void HelloVectors()
        {
            int rows = 0;
            foreach (object o in RavensightJson.GetArray(Section(), "hello"))
            {
                Dictionary<string, object> v = RavensightJson.AsObject(o);
                if (!(bool)v["engine_clock"]) continue; // Unity always has an engine clock
                rows++;
                Dictionary<string, object> mode = RavensightPlaytestControl.HelloMode(true, (bool)v["handler"], false);
                Assert.Equal(RavensightJson.Write(RavensightJson.AsObject(v["expect"])["capabilities"]), RavensightJson.Write(RavensightView3dWire.Capabilities(mode, (bool)v["view3d"])));
            }
            Assert.Equal(3, rows);
            Dictionary<string, object> none = RavensightPlaytestControl.HelloMode(false, false, false);
            Assert.Empty(RavensightView3dWire.Capabilities(none, true));
        }

        [Fact]
        public void RequestVectors()
        {
            foreach (object o in RavensightJson.GetArray(Section(), "requests"))
            {
                Dictionary<string, object> v = RavensightJson.AsObject(o);
                string name = (string)v["name"];
                string provider = (string)v["provider"];
                RavensightTimeCore core = new RavensightTimeCore();
                if (provider == "view") { object raw = v["view"]; core.ViewProvider = () => ViewOf(raw); }
                else if (provider == "no_view") core.ViewProvider = () => null;
                else if (provider == "throws") core.ViewProvider = () => { throw new InvalidOperationException("the game failed"); };
                if ((string)v["start"] == "paused") core.Handle(RavensightJson.Parse("{\"jsonrpc\":\"2.0\",\"id\":99,\"method\":\"pause\"}"));
                Dictionary<string, object> answer = core.Handle(v["request"]);
                Dictionary<string, object> expect = RavensightJson.AsObject(v["expect"]);
                if (expect.ContainsKey("error"))
                {
                    Assert.True(answer.ContainsKey("error"), name);
                    Assert.Equal(Convert.ToInt32(expect["error"]), Convert.ToInt32(RavensightJson.AsObject(answer["error"])["code"]));
                    Assert.Equal((bool)RavensightJson.AsObject(expect["after"])["paused"], core.Paused);
                    continue;
                }
                Dictionary<string, object> result = (Dictionary<string, object>)answer["result"];
                foreach (KeyValuePair<string, object> kv in RavensightJson.AsObject(expect["result"])) Near(result[kv.Key], kv.Value, name + " " + kv.Key);
                if (expect.ContainsKey("no_view3d")) Assert.False(result.ContainsKey("view3d"), name);
                else
                {
                    Assert.True(result.ContainsKey("view3d"), name);
                    Near(result["view3d"], expect["view3d"], name);
                }
            }
        }

        [Fact]
        public void TheAnswerFitsTheLineAndCarriesNoNonFiniteNumber()
        {
            RavensightView3d huge = new RavensightView3d
            {
                Camera = new RavensightCamera3d { Position = new double[] { 1, 2, 3 }, Forward = new double[] { 0, 0, 1 }, Up = new double[] { 0, 1, 0 }, Obstructed = true, ObstructedBy = new string('W', 5000) },
                Player = new RavensightBody3d { Name = new string('é', 500), Position = new double[] { 0, 0, 0 }, Velocity = new double[] { 0, 0, 0 } }
            };
            Dictionary<string, object> wire = RavensightView3dWire.Encode(huge);
            Assert.NotNull(wire);
            Assert.Equal(64, ((string)((Dictionary<string, object>)wire["camera"])["obstructed_by"]).Length);
            Assert.Equal(64, ((string)((Dictionary<string, object>)wire["player"])["name"]).Length);
            Assert.True(System.Text.Encoding.UTF8.GetByteCount(RavensightJson.Write(wire)) <= RavensightView3dWire.MaxBytes);
            Assert.Equal("😀x", RavensightView3dWire.CleanName("😀\u0001x"));
        }

        [Fact]
        public void AWallIsAContactWithinFortyFiveDegreesOfLevel()
        {
            // A Rigidbody player's collision contacts (RavensightPlaytestContact).
            Assert.True(RavensightView3dWire.IsWallNormal(1, 0, 0));
            Assert.True(RavensightView3dWire.IsWallNormal(0, 0, -2));
            Assert.True(RavensightView3dWire.IsWallNormal(0.7071068, 0.7071068, 0), "exactly 45 degrees is a wall");
            Assert.True(RavensightView3dWire.IsWallNormal(0.8, -0.6, 0), "an overhang");
            Assert.False(RavensightView3dWire.IsWallNormal(0, 1, 0), "the floor");
            Assert.False(RavensightView3dWire.IsWallNormal(0, -1, 0), "a ceiling");
            Assert.False(RavensightView3dWire.IsWallNormal(0.5, 0.866, 0), "a 30 degree slope is ground");
            Assert.False(RavensightView3dWire.IsWallNormal(0, 0, 0));
            Assert.False(RavensightView3dWire.IsWallNormal(double.NaN, 0, 1));
        }
    }
}
