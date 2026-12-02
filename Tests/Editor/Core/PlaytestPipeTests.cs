using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Xunit;

namespace RealitySE.Tests
{
    /// <summary>The playtest frames link (RavensightPlaytestPipe.cs), from playtest-pipe-vectors.json.</summary>
    public class PlaytestPipeTests
    {
        private static Dictionary<string, object> Vectors()
        {
            string path = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(ThisFile()), "playtest-pipe-vectors.json");
            return RavensightJson.AsObject(RavensightJson.Parse(System.IO.File.ReadAllText(path)));
        }

        private static string ThisFile([System.Runtime.CompilerServices.CallerFilePath] string path = "")
        {
            return path;
        }

        private static Dictionary<string, object> Section(string name)
        {
            return RavensightJson.AsObject(Vectors()[name]);
        }

        [Fact]
        public void EndpointsParseOnlyTheExactLoopbackForm()
        {
            Dictionary<string, object> e = Section("endpoints");
            foreach (object v in (List<object>)e["valid"])
            {
                int port;
                string nonce;
                Assert.True(RavensightPlaytestPipe.TryParseEndpoint((string)v, out port, out nonce));
                Assert.Equal(5000, port);
                Assert.Equal(64, nonce.Length);
            }
            foreach (object v in (List<object>)e["invalid"])
            {
                int port;
                string nonce;
                Assert.False(RavensightPlaytestPipe.TryParseEndpoint((string)v, out port, out nonce), (string)v);
            }
            Assert.False(RavensightPlaytestPipe.TryParseEndpoint(null, out _, out _));
        }

        [Fact]
        public void ActivatesOnlyOnADesktopPlayerWithTheEndpoint()
        {
            string good = (string)((List<object>)Section("endpoints")["valid"])[0];
            Func<string, string> env = n => n == RavensightPlaytestPipe.EnvName ? good : null;
            Assert.True(RavensightPlaytestPipe.ShouldActivate(env, "desktop", false));
            Assert.False(RavensightPlaytestPipe.ShouldActivate(env, "other", false));
            Assert.False(RavensightPlaytestPipe.ShouldActivate(env, "desktop", true));
            Assert.False(RavensightPlaytestPipe.ShouldActivate(n => null, "desktop", false));
            Assert.False(RavensightPlaytestPipe.ShouldActivate(null, "desktop", false));
        }

        [Fact]
        public void HandshakeMatchesTheVectorsBothWays()
        {
            Dictionary<string, object> h = Section("handshake");
            string nonce = (string)h["nonce"], gc = (string)h["game_challenge"], rc = (string)h["runner_challenge"];
            Assert.Equal(h["runner_proof"], RavensightPlaytestControl.Proof(nonce, RavensightPlaytestPipe.RunnerLabel, gc));
            string answer = RavensightPlaytestPipe.VerifyRunner("RSPTA proof " + h["runner_proof"] + " " + rc, nonce, gc);
            Assert.Equal("RSPTA proof " + h["game_proof"], answer);
            // A wrong proof, a reused challenge, or a malformed line is never answered.
            Assert.Null(RavensightPlaytestPipe.VerifyRunner("RSPTA proof " + h["game_proof"] + " " + rc, nonce, gc));
            Assert.Null(RavensightPlaytestPipe.VerifyRunner("RSPTA proof " + h["runner_proof"] + " " + gc, nonce, gc));
            Assert.Null(RavensightPlaytestPipe.VerifyRunner("RSPTA proof " + h["runner_proof"], nonce, gc));
            Assert.Null(RavensightPlaytestPipe.VerifyRunner("RSPT1 proof " + h["runner_proof"] + " " + rc, nonce, gc));
            Assert.Null(RavensightPlaytestPipe.VerifyRunner(null, nonce, gc));
            Assert.Equal("RSPTA hello " + gc, RavensightPlaytestPipe.GameHello(gc));
        }

        [Fact]
        public void RequestsParseAsTheVectorsSay()
        {
            Dictionary<string, object> r = Section("requests");
            foreach (object o in (List<object>)r["valid"])
            {
                Dictionary<string, object> v = RavensightJson.AsObject(o);
                RavensightPipeRequest req = RavensightPlaytestPipe.Parse((string)v["line"]);
                Assert.True(req.Kind == (string)v["kind"], (string)v["line"] + " parsed as " + req.Kind + " " + req.Reason);
                Assert.True(req.Seq > 0);
            }
            foreach (object o in (List<object>)r["refused"])
            {
                Dictionary<string, object> v = RavensightJson.AsObject(o);
                RavensightPipeRequest req = RavensightPlaytestPipe.Parse((string)v["line"]);
                Assert.True(req.Kind == null, (string)v["line"]);
                Assert.Equal((string)v["reason"], req.Reason);
                Assert.True(req.Seq > 0);
            }
            foreach (object o in (List<object>)r["unanswerable"])
            {
                Assert.Equal(-1, RavensightPlaytestPipe.Parse((string)o).Seq);
            }
        }

        [Fact]
        public void RequestFieldsAreRead()
        {
            RavensightPipeRequest p = RavensightPlaytestPipe.Parse("pointer 3 down right 640 360");
            Assert.Equal("down", p.Action);
            Assert.Equal("right", p.Button);
            Assert.Equal(640, p.X);
            Assert.Equal(360, p.Y);
            RavensightPipeRequest pad = RavensightPlaytestPipe.Parse("pad 7 3 1000 -1000 0 250");
            Assert.Equal(3, pad.Buttons);
            Assert.Equal(new[] { 1000, -1000, 0, 250 }, pad.Axes);
            Assert.Equal("hé", RavensightPlaytestPipe.Parse("text 12 68c3a9").Text);
            RavensightPipeRequest t = RavensightPlaytestPipe.Parse("touch 13 2 move 5 6");
            Assert.Equal(2, t.Finger);
            Assert.Equal("move", t.Action);
            Assert.Equal(-1500, RavensightPlaytestPipe.Parse("wheel 6 10 20 -1500").Amount);
            Assert.Equal("Beacon_1", RavensightPlaytestPipe.Parse("locate 15 Beacon_1").Name);
        }

        [Fact]
        public void LoggedErrorsAreKeptAndAnsweredAsTheVectorsSay()
        {
            Dictionary<string, object> v = Section("logs");
            RavensightPlaytestLogs logs = new RavensightPlaytestLogs();
            foreach (object o in (List<object>)v["add"])
            {
                List<object> e = (List<object>)o;
                logs.Add((string)e[0], (string)e[1]);
            }
            Assert.Equal((string)v["answer"], logs.Take(7));
            Assert.Equal((string)v["empty"], logs.Take(8));
            for (int i = 0; i < RavensightPlaytestLogs.MaxKept + 10; i++) logs.Add("error", "e" + i + new string('x', 300));
            Assert.Equal(RavensightPlaytestLogs.MaxKept, logs.Count);
            string first = logs.Take(9);
            Assert.True(first.Length <= RavensightPlaytestLogs.MaxLineBytes, first.Length.ToString());
            Assert.True(logs.Count > 0, "what did not fit waits for the next ask");
            Assert.True(first.StartsWith("RSPT1 logs 9 ", StringComparison.Ordinal), first.Substring(0, 30));
        }

        [Fact]
        public void KeysMapToInputSystemNames()
        {
            foreach (KeyValuePair<string, object> kv in Section("keys"))
            {
                Assert.Equal((string)kv.Value, RavensightPlaytestKeys.InputSystemKey(kv.Key));
            }
            foreach (string bad in new[] { null, "", "w", "KeyAA", "Digit10", "F0", "F13", "F01", "Shift" })
            {
                Assert.Null(RavensightPlaytestKeys.InputSystemKey(bad));
            }
        }

        [Fact]
        public void GamepadBitsMapToInputSystemButtons()
        {
            foreach (object o in (List<object>)Vectors()["gamepad"])
            {
                Dictionary<string, object> v = RavensightJson.AsObject(o);
                float lt, rt;
                uint bits = RavensightPlaytestKeys.GamepadButtons(Convert.ToInt32(v["standard"]), out lt, out rt);
                Assert.Equal(Convert.ToUInt32(v["buttons"]), bits);
                Assert.Equal(Convert.ToSingle(v["left_trigger"]), lt);
                Assert.Equal(Convert.ToSingle(v["right_trigger"]), rt);
            }
        }

        [Fact]
        public void AnswersAreFormattedAsTheCliReadsThem()
        {
            Assert.Equal("RSPT1 ok 9", RavensightPlaytestPipe.Ok(9));
            Assert.Equal("RSPT1 error 9 no_input_system", RavensightPlaytestPipe.Error(9, "no_input_system"));
            Assert.Equal("RSPT1 error 9 failed", RavensightPlaytestPipe.Error(9, "!!"));
            Assert.Equal("RSPT1 frame 4 1280 720 99", RavensightPlaytestPipe.FrameHeader(4, 1280, 720, 99));
            Assert.Equal("RSPT1 names 5 2 Beacon Door", RavensightPlaytestPipe.Names(5, new[] { "Beacon", "bad name", "Door", "Beacon" }));
            Assert.Equal("RSPT1 names 5 0", RavensightPlaytestPipe.Names(5, null));
            Assert.Equal("RSPT1 at 6 1 2.5 -3 0 1.7 0 0 0 1 0.25",
                RavensightPlaytestPipe.At(6, new double[] { 1, 2.5, -3 }, new double[] { 0, 1.7, 0 }, new double[] { 0, 0, 1 }, 0.25));
            Assert.Equal("RSPT1 hello 4 frames pointer keys", RavensightPlaytestPipe.HelloLine(new[] { "frames", "pointer", "Bad", "keys", "frames" }));
        }

        [Fact]
        public void FramePointsBecomeScreenPositionsFromTheBottomLeft()
        {
            float x, y;
            RavensightPlaytestPipe.FrameToScreen(0, 0, 1280, 720, 2560, 1440, out x, out y);
            Assert.Equal(1f, x);
            Assert.Equal(1439f, y);
            RavensightPlaytestPipe.FrameToScreen(639, 359, 1280, 720, 1280, 720, out x, out y);
            Assert.Equal(639.5f, x);
            Assert.Equal(360.5f, y);
            RavensightPlaytestPipe.FrameToScreen(10, 10, 0, 0, 100, 100, out x, out y);
            Assert.Equal(10.5f, x);
            int w, h;
            RavensightPlaytestPipe.FrameSize(2560, 1440, 1920, out w, out h);
            Assert.Equal(1920, w);
            Assert.Equal(1080, h);
            RavensightPlaytestPipe.FrameSize(960, 600, 1920, out w, out h);
            Assert.Equal(960, w);
            Assert.Equal(600, h);
        }

        /// <summary>A real loopback link: the test is the CLI.</summary>
        [Fact]
        public void TheLinkAuthenticatesThenQueuesRequestsAndAnswers()
        {
            Dictionary<string, object> h = Section("handshake");
            string nonce = (string)h["nonce"];
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            RavensightPlaytestLink link = new RavensightPlaytestLink(port, nonce, RavensightPlaytestPipe.HelloLine(new[] { "frames", "keys" }));
            try
            {
                Socket cli = null;
                for (int i = 0; i < 200 && cli == null; i++)
                {
                    link.Tick(300);
                    if (listener.Pending()) cli = listener.AcceptSocket();
                    else System.Threading.Thread.Sleep(5);
                }
                Assert.NotNull(cli);
                cli.ReceiveTimeout = 5000;
                string hello = ReadLine(cli, link);
                Assert.True(hello.StartsWith("RSPTA hello ", StringComparison.Ordinal), hello);
                string gc = hello.Substring(12);
                string rc = RavensightPlaytestControl.NewChallenge();
                Send(cli, "RSPTA proof " + RavensightPlaytestControl.Proof(nonce, RavensightPlaytestPipe.RunnerLabel, gc) + " " + rc);
                Assert.Equal("RSPTA proof " + RavensightPlaytestControl.Proof(nonce, RavensightPlaytestPipe.GameLabel, rc), ReadLine(cli, link));
                Assert.Equal("RSPT1 hello 4 frames keys", ReadLine(cli, link));
                Assert.True(link.Authenticated);
                Send(cli, "key 1 down KeyW\nkey 2 down w\nframe 3\n");
                RavensightPipeRequest req = null;
                for (int i = 0; i < 200 && !link.TryTake(out req); i++) { link.Tick(16); System.Threading.Thread.Sleep(2); }
                Assert.NotNull(req);
                Assert.Equal("key", req.Kind);
                Assert.Equal("RSPT1 error 2 bad_request", ReadLine(cli, link));
                Assert.True(link.TryTake(out req));
                Assert.Equal("frame", req.Kind);
                link.ReplyFrame(3, 2, 1, new byte[] { 1, 2, 3 });
                Assert.Equal("RSPT1 frame 3 2 1 3", ReadLine(cli, link));
                byte[] body = new byte[3];
                int got = 0;
                while (got < 3) got += cli.Receive(body, got, 3 - got, SocketFlags.None);
                Assert.Equal(new byte[] { 1, 2, 3 }, body);
                // A frame far larger than the socket's buffer goes out whole while the CLI reads it slowly.
                byte[] big = new byte[4 * 1024 * 1024];
                for (int i = 0; i < big.Length; i++) big[i] = (byte)(i * 7);
                System.Threading.Tasks.Task<byte[]> slow = System.Threading.Tasks.Task.Run(() =>
                {
                    System.Threading.Thread.Sleep(300);
                    return ReadFrame(cli, 4);
                });
                link.ReplyFrame(4, 2048, 1024, big);
                Assert.False(link.Closed);
                Assert.True(slow.Wait(10000));
                Assert.Equal(big, slow.Result);
                cli.Dispose();
                for (int i = 0; i < 200 && link.Tick(16); i++) System.Threading.Thread.Sleep(2);
                Assert.True(link.Closed);
            }
            finally
            {
                link.Dispose();
                listener.Stop();
            }
        }

        [Fact]
        public void AnImpostorRunnerIsNeverObeyed()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            RavensightPlaytestLink link = new RavensightPlaytestLink(port, (string)Section("handshake")["nonce"], RavensightPlaytestPipe.HelloLine(new[] { "frames" }));
            try
            {
                Socket cli = null;
                for (int i = 0; i < 200 && cli == null; i++)
                {
                    link.Tick(300);
                    if (listener.Pending()) cli = listener.AcceptSocket();
                    else System.Threading.Thread.Sleep(5);
                }
                Assert.NotNull(cli);
                cli.ReceiveTimeout = 5000;
                ReadLine(cli, link);
                Send(cli, "RSPTA proof " + new string('0', 64) + " " + new string('1', 64) + "\nframe 1\n");
                for (int i = 0; i < 200 && link.Tick(16); i++) System.Threading.Thread.Sleep(2);
                Assert.True(link.Closed);
                Assert.False(link.Authenticated);
                Assert.False(link.TryTake(out _));
                cli.Dispose();
            }
            finally
            {
                link.Dispose();
                listener.Stop();
            }
        }

        /// <summary>One frame answer read off the socket: its header, then exactly its PNG bytes.</summary>
        private static byte[] ReadFrame(Socket s, int seq)
        {
            StringBuilder sb = new StringBuilder();
            byte[] one = new byte[1];
            while (true)
            {
                if (s.Receive(one) != 1) throw new InvalidOperationException("closed");
                if (one[0] == 10) break;
                sb.Append((char)one[0]);
            }
            string[] parts = sb.ToString().Split(' ');
            if (parts[0] != "RSPT1" || parts[1] != "frame" || parts[2] != seq.ToString()) throw new InvalidOperationException(sb.ToString());
            byte[] body = new byte[int.Parse(parts[5])];
            int got = 0;
            while (got < body.Length)
            {
                int n = s.Receive(body, got, Math.Min(65536, body.Length - got), SocketFlags.None);
                if (n <= 0) throw new InvalidOperationException("closed");
                got += n;
                System.Threading.Thread.Sleep(1);
            }
            return body;
        }

        private static void Send(Socket s, string text)
        {
            if (!text.EndsWith("\n", StringComparison.Ordinal)) text += "\n";
            s.Send(Encoding.ASCII.GetBytes(text));
        }

        private static string ReadLine(Socket s, RavensightPlaytestLink link)
        {
            StringBuilder sb = new StringBuilder();
            byte[] one = new byte[1];
            DateTime until = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < until)
            {
                link.Tick(16);
                if (s.Available == 0) { System.Threading.Thread.Sleep(2); continue; }
                s.Receive(one);
                if (one[0] == 10) return sb.ToString();
                sb.Append((char)one[0]);
            }
            throw new TimeoutException("no line; got " + sb);
        }
    }
}
