using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace RealitySE.Tests
{
    /// <summary>
    /// Sampled positions for Level heatmaps: SamplePositions and the game's
    /// positionSampling interval from the settings and session answers.
    /// </summary>
    public class PositionSamplingTests
    {
        private static RavensightPosition? Here()
        {
            return new RavensightPosition(10.5, -2, "cave_2");
        }

        private static void Answers(Harness h, string settings, string session)
        {
            string settingsBody = settings == null
                ? "{\"trackingEnabled\":true}"
                : "{\"trackingEnabled\":true,\"positionSampling\":" + settings + "}";
            h.Transport.Routes["/settings"] = r => FakeTransport.Json(200, settingsBody);
            SessionAnswer(h, session);
        }

        private static int _tokens;

        private static void SessionAnswer(Harness h, string positionSampling)
        {
            h.Transport.Routes["/session"] = r =>
            {
                int n = System.Threading.Interlocked.Increment(ref _tokens);
                string extra = positionSampling == null ? "" : ",\"positionSampling\":" + positionSampling;
                return FakeTransport.Json(201, "{\"token\":\"tok_p" + n +
                    "\",\"expiresAt\":\"2099-01-01T00:00:00.000Z\",\"expiresIn\":86400" + extra + "}");
            };
        }

        private static async Task<List<Dictionary<string, object>>> Samples(Harness h, RavensightClient client)
        {
            await client.FlushAsync();
            return h.Transport.To("/track/batch").SelectMany(FakeTransport.EventsOf)
                .Where(e => (string)e["event"] == "rs_position")
                .Select(e => (Dictionary<string, object>)e["data"])
                .ToList();
        }

        /// <summary>Moves the clock one interval and ticks; true when a sample was queued.</summary>
        private static bool Tick(Harness h, RavensightClient client, int seconds)
        {
            h.Clock.Advance(seconds * 1000L);
            return client.TickPositionSampling();
        }

        [Fact]
        public void TheIntervalsAreTheContractSet()
        {
            Assert.Equal(new[] { 2, 5, 10, 30, 60 }, RavensightClient.PositionSampleSeconds.ToArray());
            Assert.Equal(3600, RavensightClient.MaxPositionSamples);
            Assert.Equal("rs_position", RavensightClient.PositionEventName);
        }

        [Fact]
        public void PositionIsAKnownKindWithItsOwnBuilder()
        {
            RavensightTypedEvent evt = RavensightTyped.Position(1, 2, "a");
            Assert.Equal("rs_position", evt.Name);
            Assert.Equal("position", evt.Data[RavensightTyped.KindKey]);
        }

        [Fact]
        public async Task OffByDefault()
        {
            Harness h = new Harness();
            RavensightClient client = await h.Started();
            Assert.Equal(0, client.PositionSampleIntervalSeconds);
            Assert.True(client.SamplePositions(Here));
            Assert.False(client.SamplingPositions);
            for (int i = 0; i < 5; i++) Assert.False(Tick(h, client, 60));
            Assert.Empty(await Samples(h, client));
        }

        [Fact]
        public async Task OnFromTheSessionAnswerAndTheEventIsExact()
        {
            Harness h = new Harness();
            Answers(h, null, "{\"intervalSeconds\":5}");
            RavensightClient client = await h.Started();
            Assert.Equal(5, client.PositionSampleIntervalSeconds);
            client.SamplePositions(Here);
            Assert.True(client.SamplingPositions);

            Assert.False(Tick(h, client, 4), "not before the interval");
            Assert.True(Tick(h, client, 1), "at the interval");
            Assert.False(Tick(h, client, 4));
            Assert.True(Tick(h, client, 1));

            List<Dictionary<string, object>> sent = await Samples(h, client);
            Assert.Equal(2, sent.Count);
            Dictionary<string, object> data = sent[0];
            Assert.True(data.ContainsKey("rs_event_id"));
            Dictionary<string, object> rest = data.Where(kv => kv.Key != "rs_event_id").ToDictionary(kv => kv.Key, kv => kv.Value);
            Assert.Equal(4, rest.Count);
            Assert.Equal("position", rest["rs_kind"]);
            Assert.Equal(10.5, Convert.ToDouble(rest["rs_x"]));
            Assert.Equal(-2.0, Convert.ToDouble(rest["rs_y"]));
            Assert.Equal("cave_2", rest["level"]);
        }

        [Fact]
        public async Task OnFromTheSettingsAnswer()
        {
            Harness h = new Harness();
            Answers(h, "{\"intervalSeconds\":2}", null);
            // No session opens, so only the settings answer is read.
            h.Transport.Routes["/session"] = r => FakeTransport.Json(503, "{}");
            RavensightClient client = h.Client();
            client.Begin();
            client.SamplePositions(Here);
            await client.InitAsync();
            Assert.Null(client.SessionToken);
            Assert.Equal(2, client.PositionSampleIntervalSeconds);
            int queued = client.QueueCount;
            Assert.True(Tick(h, client, 2));
            Assert.Equal(queued + 1, client.QueueCount);
        }

        [Fact]
        public async Task ANewAnswerRestartsTheTimerAndZeroStopsIt()
        {
            Harness h = new Harness();
            Answers(h, "{\"intervalSeconds\":10}", "{\"intervalSeconds\":10}");
            RavensightClient client = await h.Started();
            client.SamplePositions(Here);
            Assert.False(Tick(h, client, 6));

            // The next session answer says 30: the timer starts again from now.
            SessionAnswer(h, "{\"intervalSeconds\":30}");
            client.EnterBackground();
            h.Clock.Advance(30 * 60 * 1000);
            await client.EnterForegroundAsync();
            Assert.Equal(30, client.PositionSampleIntervalSeconds);
            Assert.True(client.SamplingPositions);
            Assert.False(Tick(h, client, 29));
            Assert.True(Tick(h, client, 1));

            // Then 0: stopped, nothing more.
            SessionAnswer(h, "{\"intervalSeconds\":0}");
            client.EnterBackground();
            h.Clock.Advance(30 * 60 * 1000);
            await client.EnterForegroundAsync();
            Assert.Equal(0, client.PositionSampleIntervalSeconds);
            Assert.False(client.SamplingPositions);
            Assert.False(Tick(h, client, 60));

            // And absent is off too.
            SessionAnswer(h, "{\"intervalSeconds\":5}");
            client.EnterBackground();
            h.Clock.Advance(30 * 60 * 1000);
            await client.EnterForegroundAsync();
            Assert.True(client.SamplingPositions);
            SessionAnswer(h, null);
            client.EnterBackground();
            h.Clock.Advance(30 * 60 * 1000);
            await client.EnterForegroundAsync();
            Assert.False(client.SamplingPositions);
        }

        [Theory]
        [InlineData("{\"intervalSeconds\":1}")]
        [InlineData("{\"intervalSeconds\":0}")]
        [InlineData("{\"intervalSeconds\":3}")]
        [InlineData("{\"intervalSeconds\":0.5}")]
        [InlineData("{\"intervalSeconds\":-5}")]
        [InlineData("{\"intervalSeconds\":120}")]
        [InlineData("{\"intervalSeconds\":\"5\"}")]
        [InlineData("{\"intervalSeconds\":null}")]
        [InlineData("{}")]
        [InlineData("\"yes\"")]
        [InlineData("5")]
        public async Task AnIntervalOutsideTheSetIsOff(string answer)
        {
            Harness h = new Harness();
            Answers(h, answer, answer);
            RavensightClient client = await h.Started();
            client.SamplePositions(Here);
            Assert.Equal(0, client.PositionSampleIntervalSeconds);
            Assert.False(client.SamplingPositions);
            Assert.False(Tick(h, client, 60));
        }

        [Fact]
        public async Task AtMost3600ASessionCountedAgainInANewSession()
        {
            Harness h = new Harness();
            Answers(h, null, "{\"intervalSeconds\":2}");
            RavensightClient client = await h.Started();
            client.SamplePositions(Here);
            int sent = 0;
            for (int i = 0; i < RavensightClient.MaxPositionSamples; i++)
            {
                if (Tick(h, client, 2)) sent++;
            }
            Assert.Equal(3600, sent);
            Assert.False(Tick(h, client, 2), "none past the cap");
            Assert.False(Tick(h, client, 2));

            client.EnterBackground();
            h.Clock.Advance(30 * 60 * 1000);
            await client.EnterForegroundAsync();
            Assert.True(Tick(h, client, 2), "a new session starts a new count");
            Assert.Equal(3601, (await Samples(h, client)).Count);
        }

        [Fact]
        public async Task NothingWithoutConsent()
        {
            Harness h = new Harness();
            Answers(h, null, "{\"intervalSeconds\":5}");
            RavensightConfig config = h.Config();
            config.Consent = RavensightConsent.OptIn;
            RavensightClient client = await h.Started(config);
            client.SamplePositions(Here);
            Assert.False(Tick(h, client, 5));
            Assert.Empty(await Samples(h, client));
        }

        [Fact]
        public async Task NothingAfterThePlayerOptsOut()
        {
            Harness h = new Harness();
            Answers(h, null, "{\"intervalSeconds\":5}");
            RavensightClient client = await h.Started();
            client.SamplePositions(Here);
            Assert.True(Tick(h, client, 5));
            client.SetTrackingEnabled(false);
            Assert.False(Tick(h, client, 5));
        }

        [Fact]
        public async Task NothingWithoutAKey()
        {
            Harness h = new Harness();
            Answers(h, "{\"intervalSeconds\":5}", "{\"intervalSeconds\":5}");
            RavensightConfig config = h.Config();
            config.IngestKey = null;
            config.Optional = true;
            RavensightClient client = await h.Started(config);
            client.SamplePositions(Here);
            Assert.False(Tick(h, client, 5));
            Assert.Empty(h.Transport.Requests);
        }

        [Fact]
        public async Task NothingWhileInactiveOrTrackingIsOffOnTheServer()
        {
            Harness h = new Harness();
            Answers(h, null, "{\"intervalSeconds\":5}");
            RavensightClient client = await h.Started();
            client.SamplePositions(Here);
            client.Enabled = false;
            Assert.False(Tick(h, client, 5));
            client.Enabled = true;
            Assert.True(Tick(h, client, 5));

            Harness off = new Harness();
            off.Transport.Routes["/settings"] = r => FakeTransport.Json(200,
                "{\"trackingEnabled\":false,\"positionSampling\":{\"intervalSeconds\":5}}");
            RavensightClient disabled = await off.Started();
            disabled.SamplePositions(Here);
            Assert.False(Tick(off, disabled, 5));
            Assert.Empty(off.Transport.To("/track/batch"));
        }

        [Fact]
        public async Task NothingWhilePausedOrInTheBackground()
        {
            Harness h = new Harness();
            Answers(h, null, "{\"intervalSeconds\":5}");
            RavensightClient client = await h.Started();
            client.SamplePositions(Here);

            client.SetApplicationPaused(true);
            Assert.False(Tick(h, client, 5), "paused");
            client.SetApplicationPaused(false);
            Assert.True(Tick(h, client, 5), "resumed");

            client.EnterBackground();
            Assert.False(Tick(h, client, 5), "in the background");
            h.Clock.Advance(1000);
            await client.EnterForegroundAsync();
            Assert.True(Tick(h, client, 5), "back in the foreground");
        }

        [Fact]
        public async Task NullFromTheGetterSendsNothingAndDoesNotWarn()
        {
            Harness h = new Harness();
            Answers(h, null, "{\"intervalSeconds\":5}");
            RavensightClient client = await h.Started();
            client.SamplePositions(() => null);
            Assert.False(Tick(h, client, 5));
            Assert.False(Tick(h, client, 5));
            Assert.Empty(await Samples(h, client));
            Assert.DoesNotContain(h.Warnings, w => w.Contains("SamplePositions"));
        }

        [Fact]
        public async Task AThrowingGetterIsCaughtAndWarnsOnce()
        {
            Harness h = new Harness();
            Answers(h, null, "{\"intervalSeconds\":5}");
            RavensightClient client = await h.Started();
            client.SamplePositions(() => { throw new InvalidOperationException("no player"); });
            Assert.False(Tick(h, client, 5));
            Assert.False(Tick(h, client, 5));
            Assert.Empty(await Samples(h, client));
            Assert.Single(h.Warnings, w => w.Contains("threw"));
            Assert.DoesNotContain(h.Warnings, w => w.Contains("no player"));
        }

        [Fact]
        public async Task ABadShapeSendsNothingAndWarnsOnce()
        {
            Harness h = new Harness();
            Answers(h, null, "{\"intervalSeconds\":5}");
            RavensightClient client = await h.Started();
            RavensightPosition?[] bad =
            {
                new RavensightPosition(double.NaN, 2, "a"),
                new RavensightPosition(1, double.PositiveInfinity, "a"),
                new RavensightPosition(1, 2, ""),
                new RavensightPosition(1, 2, null),
                new RavensightPosition(),
            };
            foreach (RavensightPosition? value in bad)
            {
                RavensightPosition? captured = value;
                client.SamplePositions(() => captured);
                Assert.False(Tick(h, client, 5));
            }
            Assert.Empty(await Samples(h, client));
            Assert.Single(h.Warnings, w => w.Contains("SamplePositions"));
        }

        [Fact]
        public async Task StopAndDisposeStopTheTimerAndANullGetterIsRefused()
        {
            Harness h = new Harness();
            Answers(h, null, "{\"intervalSeconds\":5}");
            RavensightClient client = await h.Started();
            Assert.False(client.SamplePositions(null));
            client.SamplePositions(Here);
            Assert.True(client.SamplingPositions);
            client.StopSamplingPositions();
            Assert.False(client.SamplingPositions);
            Assert.False(Tick(h, client, 5));

            client.SamplePositions(Here);
            client.Dispose();
            Assert.False(client.SamplingPositions);
            Assert.False(Tick(h, client, 5));
            Assert.False(client.SamplePositions(Here));
        }
    }
}
