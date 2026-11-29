using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Xunit;

namespace RealitySE.Tests
{
    /// <summary>
    /// Upload host check, version 1. upload-host-vectors.json is copied unchanged
    /// from the platform repo's docs/files-domain/upload-host-vectors.json.
    /// </summary>
    public class UploadHostTests
    {
        private static Dictionary<string, object> Vectors()
        {
            string path = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(ThisFile()), "upload-host-vectors.json");
            return RavensightJson.AsObject(RavensightJson.Parse(System.IO.File.ReadAllText(path)));
        }

        private static List<string> Strings(Dictionary<string, object> doc, string key)
        {
            return RavensightJson.GetArray(doc, key).Select(x => (string)x).ToList();
        }

        [Fact]
        public void EverySharedVectorMatches()
        {
            Dictionary<string, object> doc = Vectors();
            Assert.Equal(1L, Convert.ToInt64(doc["version"]));
            List<object> cases = RavensightJson.GetArray(doc, "cases");
            Assert.True(cases.Count >= 40, "the shared fixture has " + cases.Count + " cases");
            List<string> allowed = Strings(doc, "allowedHosts");
            List<string> legacy = new List<string> { RavensightJson.GetString(doc, "testLegacyHostSha256", "") };
            List<string> failures = new List<string>();
            foreach (object item in cases)
            {
                string name = RavensightJson.GetString(item, "name", "");
                string url = RavensightJson.GetString(item, "url", null);
                bool expected;
                Assert.True(RavensightJson.TryGetBool(item, "ok", out expected), name + " has ok");
                bool actual = RavensightUploadHost.IsAllowed(url, allowed, legacy);
                if (actual != expected) failures.Add(name + ": expected " + expected + ", got " + actual);
            }
            Assert.True(failures.Count == 0, string.Join("\n", failures));
        }

        [Fact]
        public void TheLengthLimitIsExact()
        {
            Dictionary<string, object> doc = Vectors();
            int limit = (int)Convert.ToInt64(doc["maxLength"]);
            Assert.Equal(8192, limit);
            Assert.Equal(limit, RavensightUploadHost.MaxLength);
            string prefix = "https://files.ravensight.io/";
            string atLimit = prefix + new string('a', limit - prefix.Length);
            Assert.Equal(limit, atLimit.Length);
            Assert.True(RavensightUploadHost.IsAllowed(atLimit), "exactly the limit is allowed");
            Assert.False(RavensightUploadHost.IsAllowed(atLimit + "a"), "one over the limit is refused");
            Assert.False(RavensightUploadHost.IsAllowed(null), "a missing address is refused");
        }

        [Fact]
        public void TheBuiltInListsMatchTheFixture()
        {
            Dictionary<string, object> doc = Vectors();
            Assert.Equal(Strings(doc, "allowedHosts"), RavensightUploadHost.AllowedHosts.ToList());
            Assert.Equal(Strings(doc, "legacyHostSha256"), RavensightUploadHost.LegacyHostSha256.ToList());
            Assert.True(RavensightUploadHost.IsAllowed("https://files.ravensight.io/reports/"), "the defaults allow our host");
            Assert.False(RavensightUploadHost.IsAllowed("https://" + RavensightJson.GetString(doc, "testLegacyHost", "") + "/"), "the test legacy host is not built in");
        }

        private static byte[] Png()
        {
            var b = new byte[24];
            Array.Copy(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, b, 8);
            Array.Copy(Encoding.ASCII.GetBytes("IHDR"), 0, b, 12, 4);
            b[19] = 1; b[23] = 1;
            return b;
        }

        private static async Task<Tuple<Harness, RavensightClient>> Pending(string url)
        {
            var h = new Harness();
            var c = await h.Started();
            h.Transport.Routes["/reports"] = r => FakeTransport.Json(201, "{\"id\":\"r\",\"status\":\"pending\"}");
            h.Transport.Routes["/reports/r/upload"] = r => FakeTransport.Json(200, "{\"url\":" + RavensightJson.Write(url) + ",\"fields\":{\"key\":\"image\"}}");
            h.Transport.Routes["/reports/r/finalize"] = r => FakeTransport.Json(202, "{\"id\":\"r\",\"status\":\"processing\"}");
            return Tuple.Create(h, c);
        }

        [Theory]
        [InlineData("https://files.ravensight.io.example.com/upload")]
        [InlineData("https://example.com@files.ravensight.io/")]
        [InlineData("https://storage.example/upload")]
        [InlineData("https://files.ravensight.io:443/upload")]
        public async Task ARefusedAddressSendsNothing(string url)
        {
            var setup = await Pending(url);
            var h = setup.Item1;
            int before = h.Transport.Requests.Count;
            var error = await Assert.ThrowsAsync<RavensightException>(() => setup.Item2.SubmitReportAsync(new RavensightReport("x", Png(), capturedAt: h.Clock.NowMs / 1000)));
            Assert.Equal("invalid_upload", error.Code);
            List<string> sent = h.Transport.Requests.Skip(before).Select(FakeTransport.PathOf).ToList();
            Assert.Equal(new List<string> { "/reports", "/reports/r/upload" }, sent);
            Assert.Empty(h.Transport.To("/reports/r/finalize"));
        }

        [Fact]
        public async Task ARedirectIsAFailedUploadAndIsNotFollowed()
        {
            var setup = await Pending("https://files.ravensight.io/upload");
            var h = setup.Item1;
            h.Transport.Routes["https://files.ravensight.io/upload"] = r => FakeTransport.Json(302, "");
            var error = await Assert.ThrowsAsync<RavensightException>(() => setup.Item2.SubmitReportAsync(new RavensightReport("x", Png(), capturedAt: h.Clock.NowMs / 1000)));
            Assert.Equal("upload_failed", error.Code);
            var upload = Assert.Single(h.Transport.Requests.Where(r => r.Url.StartsWith("https://files.ravensight.io")));
            Assert.True(upload.NoRedirect, "the upload asks the transport not to follow redirects");
            Assert.Equal("https://files.ravensight.io/upload", upload.Url);
            Assert.Empty(h.Transport.To("/reports/r/finalize"));
        }

        private static string ThisFile([System.Runtime.CompilerServices.CallerFilePath] string path = "")
        {
            return path;
        }
    }
}
