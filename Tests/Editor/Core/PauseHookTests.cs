using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Xunit;

namespace RealitySE.Tests
{
    /// <summary>
    /// The playtest pause hook. pause-hook-vectors.json is copied unchanged from
    /// the platform repo's docs/playtest/pause-hook-vectors.json.
    /// </summary>
    public class PauseHookTests
    {
        private const string Nonce = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

        private static Dictionary<string, object> Vectors()
        {
            string path = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(ThisFile()), "pause-hook-vectors.json");
            return RavensightJson.AsObject(RavensightJson.Parse(System.IO.File.ReadAllText(path)));
        }

        private static string ThisFile([System.Runtime.CompilerServices.CallerFilePath] string path = "")
        {
            return path;
        }

        private static bool Same(object a, object b)
        {
            if (IsNumber(a) && IsNumber(b)) return Math.Abs(Convert.ToDouble(a) - Convert.ToDouble(b)) < 0.001;
            return Equals(a, b);
        }

        private static bool IsNumber(object v)
        {
            return v is double || v is int || v is long;
        }

        private static void Subset(Dictionary<string, object> actual, Dictionary<string, object> expected, string label)
        {
            foreach (KeyValuePair<string, object> kv in expected)
            {
                Assert.True(actual.ContainsKey(kv.Key) && Same(actual[kv.Key], kv.Value),
                    label + ": " + kv.Key + " is " + (actual.ContainsKey(kv.Key) ? actual[kv.Key] : "missing") + ", want " + kv.Value);
            }
        }

        [Fact]
        public void ControlStringVectors()
        {
            foreach (object o in RavensightJson.GetArray(Vectors(), "control_strings"))
            {
                Dictionary<string, object> v = RavensightJson.AsObject(o);
                int port;
                string nonce;
                bool ok = RavensightPlaytestControl.TryParse((string)v["value"], out port, out nonce);
                Assert.True(ok == (bool)v["valid"], "control string " + v["value"]);
                if (ok)
                {
                    Assert.Equal(Convert.ToInt32(v["port"]), port);
                    Assert.Equal((string)v["nonce"], nonce);
                }
            }
        }

        [Fact]
        public void ActivationVectors()
        {
            foreach (object o in RavensightJson.GetArray(Vectors(), "activation"))
            {
                Dictionary<string, object> v = RavensightJson.AsObject(o);
                Dictionary<string, object> env = RavensightJson.AsObject(v["env"]);
                Func<string, string> read = name => env.ContainsKey(name) ? (string)env[name] : null;
                Assert.True(RavensightPlaytestControl.ShouldActivate(read, (string)v["platform"], (bool)v["switched_off"]) == (bool)v["active"], (string)v["name"]);
            }
        }

        [Fact]
        public void RequestVectors()
        {
            foreach (object o in RavensightJson.GetArray(Vectors(), "requests"))
            {
                Dictionary<string, object> v = RavensightJson.AsObject(o);
                string name = (string)v["name"];
                RavensightTimeCore core = new RavensightTimeCore();
                if ((string)v["start"] == "paused") core.Handle(RavensightJson.Parse("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"pause\"}"));
                Dictionary<string, object> answer = core.Handle(v["request"]);
                Dictionary<string, object> expect = RavensightJson.AsObject(v["expect"]);
                if (expect.ContainsKey("error"))
                {
                    Assert.True(answer.ContainsKey("error"), name);
                    Assert.True(Same(RavensightJson.AsObject(answer["error"])["code"], expect["error"]), name + " code");
                    Subset(core.State(), RavensightJson.AsObject(expect["after"]), name);
                }
                else
                {
                    Assert.True(answer.ContainsKey("result"), name);
                    Subset((Dictionary<string, object>)answer["result"], RavensightJson.AsObject(expect["result"]), name);
                }
            }
        }

        [Fact]
        public void SessionVectors()
        {
            foreach (object o in RavensightJson.GetArray(Vectors(), "sessions"))
            {
                Dictionary<string, object> session = RavensightJson.AsObject(o);
                // "handler": true runs with a recording game handler that accepts
                // until a handler_refuses step says otherwise.
                bool refuses = false;
                double? lastAsked = null;
                Func<double, bool> recorder = scale => { lastAsked = scale; return !refuses; };
                bool hooked = session.ContainsKey("handler") && (bool)session["handler"];
                RavensightTimeCore core = hooked ? new RavensightTimeCore(1.0, recorder) : new RavensightTimeCore();
                List<Dictionary<string, object>> held = new List<Dictionary<string, object>>();
                foreach (object s in RavensightJson.GetArray(session, "steps"))
                {
                    Dictionary<string, object> step = RavensightJson.AsObject(s);
                    string label = session["name"] + ": " + RavensightJson.Write(step);
                    if (step.ContainsKey("handler_refuses")) refuses = (bool)step["handler_refuses"];
                    else if (step.ContainsKey("expect_handler_scale"))
                        Assert.True(lastAsked.HasValue && Same(lastAsked.Value, step["expect_handler_scale"]), label + " (handler last asked " + lastAsked + ")");
                    else if (step.ContainsKey("frame"))
                    {
                        Dictionary<string, object> f = RavensightJson.AsObject(step["frame"]);
                        core.Frame((double)f["real_ms"], f.ContainsKey("scaled_ms") ? (double?)(double)f["scaled_ms"] : null);
                        held.AddRange(core.Take());
                    }
                    else if (step.ContainsKey("request"))
                    {
                        Dictionary<string, object> answer = core.Handle(step["request"]);
                        if (step["expect"] is string) Assert.True(answer == null, label);
                        else if (RavensightJson.AsObject(step["expect"]).ContainsKey("error"))
                        {
                            Assert.True(answer != null && answer.ContainsKey("error"), label);
                            Assert.True(Same(RavensightJson.AsObject(answer["error"])["code"], RavensightJson.AsObject(step["expect"])["error"]), label + " code");
                        }
                        else
                        {
                            Assert.True(answer != null && answer.ContainsKey("result"), label);
                            Subset((Dictionary<string, object>)answer["result"], RavensightJson.AsObject(RavensightJson.AsObject(step["expect"])["result"]), label);
                        }
                    }
                    else if (step.ContainsKey("expect_state")) Subset(core.State(), RavensightJson.AsObject(step["expect_state"]), label);
                    else if (step.ContainsKey("expect_no_answer")) Assert.True(held.Count == 0, label);
                    else if (step.ContainsKey("expect_answer"))
                    {
                        Dictionary<string, object> want = RavensightJson.AsObject(step["expect_answer"]);
                        Dictionary<string, object> found = held.Find(m => m.ContainsKey("id") && Same(m["id"], want["id"]));
                        Assert.True(found != null, label);
                        Subset((Dictionary<string, object>)found["result"], RavensightJson.AsObject(want["result"]), label);
                        held.Remove(found);
                    }
                    else if (step.ContainsKey("expect_notification"))
                    {
                        Dictionary<string, object> want = RavensightJson.AsObject(step["expect_notification"]);
                        Dictionary<string, object> note = held.Find(m => m.ContainsKey("method") && (string)m["method"] == (string)want["method"]);
                        Assert.True(note != null, label);
                        Subset((Dictionary<string, object>)note["params"], RavensightJson.AsObject(want["params"]), label);
                        held.Remove(note);
                    }
                    else if (step.ContainsKey("disconnect")) core.DisconnectRunner();
                    else if (step.ContainsKey("expect_engine_scale")) Assert.True(Same(core.EngineScale, step["expect_engine_scale"]), label);
                    else Assert.True(false, "unknown step " + label);
                }
            }
        }

        [Fact]
        public void HelloModeVectors()
        {
            int rows = 0;
            foreach (object o in RavensightJson.GetArray(RavensightJson.AsObject(Vectors()["hello_modes"]), "cases"))
            {
                Dictionary<string, object> c = RavensightJson.AsObject(o);
                if (!(bool)c["engine_clock"]) continue; // Unity always has an engine clock
                rows++;
                Dictionary<string, object> got = RavensightPlaytestControl.HelloMode(true, (bool)c["handler"], (bool)c["unscaled_time_stops"]);
                Dictionary<string, object> want = RavensightJson.AsObject(c["expect"]);
                string name = (string)c["name"];
                Assert.True(Equals(want["pause_mode"], got["pause_mode"]), name + " pause_mode");
                Assert.True(Equals(want["unscaled_time"], got["unscaled_time"]), name + " unscaled_time");
                Assert.Equal(RavensightJson.Write(want["capabilities"]), RavensightJson.Write(got["capabilities"]));
            }
            Assert.Equal(3, rows);
        }

        [Fact]
        public void ARefusingHandlerAnswersMinus32000AndChangesNothing()
        {
            RavensightTimeCore core = new RavensightTimeCore(1.0, s => false);
            Dictionary<string, object> answer = core.Handle(RavensightJson.Parse("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"pause\"}"));
            Assert.Equal(-32000, Convert.ToInt32(((Dictionary<string, object>)answer["error"])["code"]));
            Assert.False(core.Paused);
            RavensightTimeCore throwing = new RavensightTimeCore(1.0, s => { throw new InvalidOperationException(); });
            Assert.True(throwing.Handle(RavensightJson.Parse("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"pause\"}")).ContainsKey("error"));
        }

        // --- Live loopback session: this test plays the runner ---------------------

        private sealed class Runner : IDisposable
        {
            public readonly TcpListener Listener = new TcpListener(IPAddress.Loopback, 0);
            public Socket Peer;
            private readonly List<byte> _buf = new List<byte>();
            public double EngineScale = 1.0;
            public RavensightPlaytestChannel Channel;
            /// <summary>Makes the game's handler refuse every scale (EngineScale stays put).</summary>
            public bool Refuse;
            public readonly List<double> Asked = new List<double>();

            public Runner()
            {
                Listener.Start();
                int port = ((IPEndPoint)Listener.LocalEndpoint).Port;
                RavensightTimeCore core = new RavensightTimeCore(1.0, s => { Asked.Add(s); if (Refuse) return false; EngineScale = s; return true; });
                RavensightPlaytestChannel channel = null;
                channel = new RavensightPlaytestChannel(port, Nonce, core, () =>
                {
                    Dictionary<string, object> p = channel.HelloParams("run_live", RavensightPlaytestControl.HelloMode(true, false, false));
                    p["sdk"] = "unity";
                    return new Dictionary<string, object> { { "jsonrpc", "2.0" }, { "id", 0 }, { "method", "hello" }, { "params", p } };
                });
                Channel = channel;
            }

            /// <summary>Ticks the game at 5 ms frames (scaled by its engine scale) until done or 3 s.</summary>
            public void Run(Func<bool> done, int maxMs = 3000)
            {
                DateTime until = DateTime.UtcNow.AddMilliseconds(maxMs);
                while (!done() && DateTime.UtcNow < until)
                {
                    Channel.Tick(5, 5 * EngineScale);
                    if (Peer == null && Listener.Pending()) Peer = Listener.AcceptSocket();
                    System.Threading.Thread.Sleep(1);
                }
            }

            public Dictionary<string, object> Read()
            {
                Dictionary<string, object> line = null;
                Run(() =>
                {
                    if (Peer != null && Peer.Available > 0)
                    {
                        byte[] chunk = new byte[Peer.Available];
                        int n = Peer.Receive(chunk);
                        for (int i = 0; i < n; i++) _buf.Add(chunk[i]);
                    }
                    int end = _buf.IndexOf((byte)10);
                    if (end == -1) return false;
                    line = RavensightJson.AsObject(RavensightJson.Parse(Encoding.UTF8.GetString(_buf.GetRange(0, end).ToArray())));
                    _buf.RemoveRange(0, end + 1);
                    return true;
                });
                return line;
            }

            /// <summary>The runner's steps 2 and 4: answer the hello and check the game's proof.</summary>
            public void Prove(Dictionary<string, object> hello)
            {
                string gc = (string)RavensightJson.AsObject(hello["params"])["game_challenge"];
                string rc = RavensightPlaytestControl.NewChallenge();
                Write("{\"jsonrpc\":\"2.0\",\"id\":0,\"result\":{\"protocol\":1,\"runner_proof\":\"" + RavensightPlaytestControl.Proof(Nonce, "runner", gc) + "\",\"runner_challenge\":\"" + rc + "\"}}");
                Dictionary<string, object> step3 = Read();
                Assert.True(step3 != null && "hello_proof".Equals(step3["method"]), "the game sends its proof");
                Assert.True(RavensightPlaytestControl.SameHex(RavensightJson.AsObject(step3["params"])["game_proof"], RavensightPlaytestControl.Proof(Nonce, "game", rc)), "the game proves the nonce");
            }

            public void Write(string json)
            {
                Peer.Send(Encoding.UTF8.GetBytes(json + "\n"));
            }

            public void Dispose()
            {
                Channel.Dispose();
                if (Peer != null) Peer.Dispose();
                Listener.Stop();
            }
        }

        private static Dictionary<string, object> Result(Dictionary<string, object> m)
        {
            return (Dictionary<string, object>)m["result"];
        }

        [Fact]
        public void LiveSessionPausesAdvancesSlowsAndResumesWhenTheRunnerGoes()
        {
            using (Runner r = new Runner())
            {
                Dictionary<string, object> hello = r.Read();
                Assert.Equal("hello", hello["method"]);
                Dictionary<string, object> p = RavensightJson.AsObject(hello["params"]);
                Assert.False(p.ContainsKey("nonce"));
                Assert.False(RavensightJson.Write(hello).Contains(Nonce), "the hello never carries the nonce");
                Assert.True(RavensightPlaytestControl.IsHex64(p["game_challenge"]));
                Assert.Equal("run_live", p["run_id"]);
                r.Prove(hello);
                Assert.True(r.Channel.Authenticated);
                r.Write("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"pause\"}");
                Dictionary<string, object> a1 = r.Read();
                Assert.True(Result(a1)["paused"] is bool && (bool)Result(a1)["paused"]);
                Assert.Equal(0.0, r.EngineScale);
                double frozen = Convert.ToDouble(Result(a1)["clock_ms"]);
                r.Run(() => false, 100);
                r.Write("{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"state\"}");
                Assert.True(Math.Abs(frozen - Convert.ToDouble(Result(r.Read())["clock_ms"])) < 0.001, "the clock stood still");
                r.Write("{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"advance\",\"params\":{\"ms\":100}}");
                Dictionary<string, object> a3 = r.Read();
                Assert.True(Convert.ToDouble(Result(a3)["advanced_ms"]) >= 100);
                Assert.False(Result(a3).ContainsKey("cut_short"));
                Assert.Equal(0.0, r.EngineScale);
                r.Write("{\"jsonrpc\":\"2.0\",\"id\":4,\"method\":\"time_scale\",\"params\":{\"scale\":0.5}}");
                r.Write("{\"jsonrpc\":\"2.0\",\"id\":5,\"method\":\"resume\"}");
                Assert.Equal(4.0, Convert.ToDouble(r.Read()["id"]));
                Assert.Equal(5.0, Convert.ToDouble(r.Read()["id"]));
                Assert.Equal(0.5, r.EngineScale);
                r.Write("{\"jsonrpc\":\"2.0\",\"id\":6,\"method\":\"pause\"}");
                r.Read();
                Assert.Equal(0.0, r.EngineScale);
                r.Peer.Shutdown(SocketShutdown.Both);
                r.Peer.Dispose();
                r.Peer = null;
                r.Run(() => r.Channel.Closed, 2000);
                Assert.True(r.Channel.Closed);
                Assert.Equal(1.0, r.EngineScale);
            }
        }

        /// <summary>
        /// The game's handler refuses the watchdog's resume: the pause still
        /// ends, the runner hears handler_refused, the clock counts again, and
        /// the next pause asks the handler as usual.
        /// </summary>
        [Fact]
        public void TheWatchdogEndsAPauseTheHandlerRefusesLive()
        {
            using (Runner r = new Runner())
            {
                Dictionary<string, object> hello = r.Read();
                Assert.Equal("engine", RavensightJson.AsObject(hello["params"])["pause_mode"]);
                r.Prove(hello);
                r.Write("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"pause\",\"params\":{\"timeout_ms\":1000}}");
                Assert.True((bool)Result(r.Read())["paused"]);
                r.Refuse = true;
                Dictionary<string, object> note = r.Read();
                Assert.True(note != null && "auto_resumed".Equals(note["method"]), "auto_resumed");
                Assert.True((bool)RavensightJson.AsObject(note["params"])["handler_refused"], "handler_refused");
                Assert.Equal(new List<double> { 0.0, 1.0 }, r.Asked);
                Assert.False(r.Channel.Core.Paused);
                Assert.Equal(1.0, r.Channel.Core.EngineScale);
                r.Write("{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"state\"}");
                Dictionary<string, object> state = Result(r.Read());
                Assert.False((bool)state["paused"]);
                r.Refuse = false;
                r.Write("{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"pause\"}");
                Assert.True((bool)Result(r.Read())["paused"]);
                Assert.Equal(new List<double> { 0.0, 1.0, 0.0 }, r.Asked);
                r.Refuse = true;
                r.Peer.Shutdown(SocketShutdown.Both);
                r.Peer.Dispose();
                r.Peer = null;
                r.Run(() => r.Channel.Closed, 2000);
                Assert.True(r.Channel.Closed);
                Assert.False(r.Channel.Core.Paused);
                Assert.Equal(1.0, r.Asked[r.Asked.Count - 1]);
            }
        }

        [Fact]
        public void HandshakeProofVectors()
        {
            Dictionary<string, object> hs = RavensightJson.AsObject(Vectors()["handshake"]);
            foreach (object o in RavensightJson.GetArray(hs, "proofs"))
            {
                Dictionary<string, object> v = RavensightJson.AsObject(o);
                Assert.Equal((string)v["proof"], RavensightPlaytestControl.Proof((string)v["nonce"], (string)v["label"], (string)v["challenge"]));
            }
            Dictionary<string, object> g = RavensightJson.AsObject(hs["game"]);
            Dictionary<string, object> accept = RavensightJson.AsObject(g["accept"]);
            Assert.Equal((string)accept["game_proof"], RavensightPlaytestControl.VerifyRunnerAnswer(accept["answer"], (string)g["nonce"], (string)g["game_challenge"]));
            foreach (object o in RavensightJson.GetArray(g, "rejects"))
            {
                Dictionary<string, object> v = RavensightJson.AsObject(o);
                Assert.True(RavensightPlaytestControl.VerifyRunnerAnswer(RavensightJson.Parse((string)v["line"]), (string)g["nonce"], (string)g["game_challenge"]) == null, "refused: " + v["name"]);
            }
            Assert.False(RavensightPlaytestControl.SameHex(new string('\u00e9', 64), new string('a', 64)));
            Assert.False(RavensightPlaytestControl.SameHex(new string('A', 64), new string('A', 64)));
            Assert.NotEqual(RavensightPlaytestControl.NewChallenge(), RavensightPlaytestControl.NewChallenge());
        }

        /// <summary>Every refused step 2 answer from the vectors, live, followed by a pause: the game closes and never pauses.</summary>
        [Fact]
        public void EveryRefusedAnswerClosesLiveAndNothingIsObeyed()
        {
            Dictionary<string, object> g = RavensightJson.AsObject(RavensightJson.AsObject(Vectors()["handshake"])["game"]);
            List<string> lines = new List<string>();
            foreach (object o in RavensightJson.GetArray(g, "rejects")) lines.Add((string)RavensightJson.AsObject(o)["line"]);
            lines.Add("{\"jsonrpc\":\"2.0\",\"id\":0,\"result\":{\"ok\":true,\"protocol\":1}}");
            foreach (string line in lines)
            {
                using (Runner r = new Runner())
                {
                    r.Read();
                    r.Write(line);
                    r.Write("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"pause\"}");
                    r.Run(() => r.Channel.Closed, 2000);
                    Assert.True(r.Channel.Closed, line);
                    Assert.False(r.Channel.Authenticated, line);
                    Assert.Equal(1.0, r.EngineScale);
                }
            }
        }

        [Fact]
        public void AReplayedChallengeOrARunnerWithoutTheNonceIsRefusedLive()
        {
            using (Runner r = new Runner())
            {
                string gc = (string)RavensightJson.AsObject(r.Read()["params"])["game_challenge"];
                r.Write("{\"jsonrpc\":\"2.0\",\"id\":0,\"result\":{\"protocol\":1,\"runner_proof\":\"" + RavensightPlaytestControl.Proof(Nonce, "runner", gc) + "\",\"runner_challenge\":\"" + gc + "\"}}");
                r.Run(() => r.Channel.Closed, 2000);
                Assert.True(r.Channel.Closed);
                Assert.False(r.Channel.Authenticated);
            }
            using (Runner r = new Runner())
            {
                string gc = (string)RavensightJson.AsObject(r.Read()["params"])["game_challenge"];
                r.Write("{\"jsonrpc\":\"2.0\",\"id\":0,\"result\":{\"protocol\":1,\"runner_proof\":\"" + RavensightPlaytestControl.Proof(new string('f', 64), "runner", gc) + "\",\"runner_challenge\":\"" + RavensightPlaytestControl.NewChallenge() + "\"}}");
                r.Run(() => r.Channel.Closed, 2000);
                Assert.True(r.Channel.Closed);
                Assert.Equal(1.0, r.EngineScale);
            }
        }

        [Fact]
        public void InvalidUtf8AndGarbageAfterTheHandshakeCloseAndResume()
        {
            using (Runner r = new Runner())
            {
                r.Prove(r.Read());
                r.Write("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"pause\"}");
                r.Read();
                Assert.Equal(0.0, r.EngineScale);
                r.Peer.Send(new byte[] { 0xff, 0xfe, 0x7b, 10 });
                r.Run(() => r.Channel.Closed, 2000);
                Assert.True(r.Channel.Closed);
                Assert.Equal(1.0, r.EngineScale);
            }
        }

        [Fact]
        public void NoRunnerListeningGivesUpAfterTheRetryBudget()
        {
            TcpListener l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            int port = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            RavensightPlaytestChannel channel = new RavensightPlaytestChannel(port, Nonce, new RavensightTimeCore(), () => new Dictionary<string, object>());
            DateTime until = DateTime.UtcNow.AddSeconds(15);
            while (!channel.Closed && DateTime.UtcNow < until)
            {
                channel.Tick(50, 50);
                System.Threading.Thread.Sleep(2);
            }
            Assert.True(channel.Closed);
            Assert.False(channel.Authenticated);
        }
    }
}
