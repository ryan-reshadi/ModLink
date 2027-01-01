using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace ModLink
{
    // Only the test runner fetches an installer. Reuse the feed's anonymous,
    // bounded downloader without exposing a general download API to the app.
    internal sealed partial class UpdateFeed
    {
        internal void VerifyPublishedSetup(Version version, byte[] expected)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            string address = Releases + "download/v" + version.ToString(3) + "/ModLink-Setup.exe";
            var actual = DownloadAsync(address, expected.Length, false, timeout.Token).GetAwaiter().GetResult();
            if (!actual.SequenceEqual(expected))
                throw new InvalidDataException("Published installer differs from the tested installer.");
        }
    }

    internal static class UpdateFeedTests
    {
        const string Base = "https://github.com/ryan-reshadi/ModLink/releases/";
        const string Latest = Base + "latest/download/ModLink-update.json";
        const string Zip = Base + "download/v0.10.0/ModLink-portable.zip";

        sealed class Transport : HttpMessageHandler
        {
            readonly Queue<HttpResponseMessage> replies;
            internal readonly List<string> Requests = new List<string>();
            internal Transport(params HttpResponseMessage[] replies) => this.replies = new Queue<HttpResponseMessage>(replies);

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            {
                if (request.Method != HttpMethod.Get || request.Headers.Authorization != null ||
                    request.Headers.Contains("Cookie") || request.Content != null)
                    throw new Exception("App update request must be an anonymous GET.");
                Requests.Add(request.RequestUri.AbsoluteUri);
                if (replies.Count == 0) throw new Exception("Unexpected app update request.");
                return Task.FromResult(replies.Dequeue());
            }
        }

        sealed class CancelOnRead : MemoryStream
        {
            readonly CancellationTokenSource cancel;
            internal CancelOnRead(CancellationTokenSource cancel) : base(new byte[1]) => this.cancel = cancel;
            public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token)
            {
                cancel.Cancel();
                return Task.FromResult(0);
            }
        }

        static HttpResponseMessage Bytes(byte[] data) =>
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(data) };
        static HttpResponseMessage Redirect(string target) =>
            new HttpResponseMessage(HttpStatusCode.Redirect) { Headers = { Location = new Uri(target, UriKind.RelativeOrAbsolute) } };

        // Test the actual package using the public key embedded in the executable.
        // The live variant reads the public assets without executing downloads.
        internal static void VerifyRelease(string bin, bool live)
        {
            string path = Path.Combine(bin, "ModLink.exe");
            var app = Assembly.LoadFile(path);
            using var reader = new StreamReader(app.GetManifestResourceStream("ModLink.updateKey")
                ?? throw new InvalidDataException("Build an official package to verify updates."));
            string pin = reader.ReadToEnd().Trim();
            var version = new Version(app.GetName().Version.ToString(3));
            var transport = live ? null : new Transport(
                Bytes(File.ReadAllBytes(Path.Combine(bin, "ModLink-update.json"))),
                Bytes(File.ReadAllBytes(Path.Combine(bin, "ModLink-portable.zip"))));
            using var feed = live ? new UpdateFeed(pin) : new UpdateFeed(pin, transport);
            var update = feed.CheckAsync(new Version(0,0,0), CancellationToken.None).GetAwaiter().GetResult();
            if (update == null || update.Version != version || Files.Digest(update.Executable) != Files.Hash(path))
                throw new InvalidDataException("Signed update differs from the tested executable.");
            if (live)
                feed.VerifyPublishedSetup(version, File.ReadAllBytes(Path.Combine(bin, "ModLink-Setup.exe")));
            Console.WriteLine("Verified " + (live ? "published installer and update" : "local update") + " for ModLink " + version + ".");
        }

        static byte[] Package(byte[] data, params string[] names)
        {
            using var bytes = new MemoryStream();
            using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, true))
                foreach (var name in names)
                {
                    using var entry = zip.CreateEntry(name).Open();
                    entry.Write(data, 0, data.Length);
                }
            return bytes.ToArray();
        }

        public static void Run(string root)
        {
            int checks = 0;
            void Check(bool ok, string label)
            {
                if (!ok) throw new Exception("App update check failed: " + label);
                checks++;
            }
            using var key = new RSACng(3072);
            string pin = Convert.ToBase64String(key.ExportParameters(false).Modulus);
            byte[] exe = Encoding.UTF8.GetBytes("Synthetic ModLink executable.");
            byte[] package = Package(exe, "ModLink.exe");
            string zipHash = Files.Digest(package), exeHash = Files.Digest(exe);
            byte[] Metadata(string version = "0.10.0", string zip = null, string app = null, string signature = null)
            {
                zip ??= zipHash;
                app ??= exeHash;
                var signed = Encoding.UTF8.GetBytes($"ModLink Windows update v1\n{version}\n{zip}\n{app}\n");
                signature ??= Convert.ToBase64String(key.SignData(signed, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
                var notice = new { Version = version, ZipSha256 = zip, ExeSha256 = app, Signature = signature };
                return Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(notice));
            }
            byte[] metadata = Metadata();
            AppUpdate RunCheck(Transport http, CancellationToken token = default, string publicKey = null)
            {
                using var feed = new UpdateFeed(publicKey ?? pin, http);
                return feed.CheckAsync(new Version(0, 9, 1, 42), token).GetAwaiter().GetResult();
            }
            void Reject<T>(Transport http, string label, CancellationToken token = default, string publicKey = null)
                where T : Exception
            {
                try { RunCheck(http, token, publicKey); }
                catch (T) { checks++; return; }
                throw new Exception("Expected rejection: " + label);
            }

            const string manifestPath = "/ryan-reshadi/ModLink/releases/download/v0.10.0/ModLink-update.json";
            const string cdn = "https://release-assets.githubusercontent.com/file?id=1";
            var success = new Transport(Redirect(manifestPath), Redirect(cdn), Bytes(metadata),
                Redirect("https://objects.githubusercontent.com/zip"), Bytes(package));
            var update = RunCheck(success);
            Check(success.Requests.SequenceEqual(new[] { Latest, "https://github.com" + manifestPath, cdn, Zip,
                "https://objects.githubusercontent.com/zip" }), "anonymous latest and version-pinned URLs");
            Check(update.Version == new Version(0, 10, 0) && update.Executable.SequenceEqual(exe), "verified upgrade");
            byte[] setup = Encoding.UTF8.GetBytes("Synthetic ModLink installer.");
            var installer = new Transport(Redirect(cdn), Bytes(setup));
            using (var feed = new UpdateFeed(pin, installer)) feed.VerifyPublishedSetup(update.Version, setup);
            Check(installer.Requests.SequenceEqual(new[] { Base + "download/v0.10.0/ModLink-Setup.exe", cdn }),
                "anonymous version-pinned installer verification");
            byte[] changedSetup = (byte[])setup.Clone();
            changedSetup[0] ^= 1;
            using (var feed = new UpdateFeed(pin, new Transport(Bytes(changedSetup))))
            {
                bool rejected = false;
                try { feed.VerifyPublishedSetup(update.Version, setup); }
                catch (InvalidDataException) { rejected = true; }
                Check(rejected, "rejection of altered installer");
            }
            foreach (var version in new[] { "0.9.1", "0.9.0" })
                Check(RunCheck(new Transport(Bytes(Metadata(version)))) == null, "no download for existing or older app");
            Check(RunCheck(new Transport(new HttpResponseMessage(HttpStatusCode.NotFound))) == null, "legacy release");
            Reject<IOException>(new Transport(new HttpResponseMessage(HttpStatusCode.Forbidden)), "restricted manifest");
            Reject<IOException>(new Transport(Bytes(metadata), new HttpResponseMessage(HttpStatusCode.NotFound)), "missing ZIP");

            foreach (var version in new[] { "00.10.0", "1.0", "1.0.0.0", "1.2.3-rc1", "1.2.3\n", "1.2.3/other" })
                Reject<InvalidDataException>(new Transport(Bytes(Metadata(version))), "noncanonical version");
            Reject<InvalidDataException>(new Transport(Bytes(Metadata(zip: zipHash.ToUpperInvariant()))), "noncanonical hash");
            Reject<InvalidDataException>(new Transport(Bytes(Metadata(signature: "invalid"))), "malformed signature");
            using (var other = new RSACng(3072))
                Reject<InvalidDataException>(new Transport(Bytes(metadata)), "wrong key", default,
                    Convert.ToBase64String(other.ExportParameters(false).Modulus));
            foreach (string original in new[] { "0.10.0", zipHash, exeHash })
            {
                var changed = original == "0.10.0" ? "9.10.0" : new string('a', 64);
                var tampered = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(metadata).Replace(original, changed));
                Reject<InvalidDataException>(new Transport(Bytes(tampered)), "changed signed field");
            }

            foreach (var location in new[] { "http://github.com/", "https://github.com.example.org/",
                "https://github.com/another/pack/releases/download/v1/ModLink-update.json", "https://user@" + cdn.Substring(8),
                "https://objects.githubusercontent.com:9999/x", cdn + "#unexpected" })
                Reject<InvalidDataException>(new Transport(Redirect(location)), "untrusted redirect");
            Reject<IOException>(new Transport(Enumerable.Range(0, 5).Select(i => Redirect(cdn)).ToArray()), "redirect loop");
            Reject<InvalidDataException>(new Transport(Bytes(metadata), Redirect("https://example.org/archive")), "ZIP redirect");
            Reject<InvalidDataException>(new Transport(Bytes(metadata), Bytes(exe)), "incorrect downloaded ZIP hash");
            Reject<InvalidDataException>(new Transport(Bytes(Metadata(app: zipHash)), Bytes(package)), "incorrect unpacked hash");
            foreach (byte[] invalid in new[] { Package(exe, "../ModLink.exe"), Package(exe, "ModLink.exe", "other.exe"),
                Package(exe, "modlink.exe"), Package(Array.Empty<byte>(), "ModLink.exe"),
                Package(new byte[8 * 1024 * 1024 + 1], "ModLink.exe") })
                Reject<InvalidDataException>(new Transport(Bytes(Metadata(zip: Files.Digest(invalid))), Bytes(invalid)), "ZIP layout or size");
            var truncated = Bytes(package);
            truncated.Content.Headers.ContentLength = package.Length + 1;
            Reject<InvalidDataException>(new Transport(Bytes(metadata), truncated), "truncated ZIP body");
            var oversized = Bytes(package);
            oversized.Content.Headers.ContentLength = 4 * 1024 * 1024 + 1;
            Reject<InvalidDataException>(new Transport(Bytes(metadata), oversized), "excessive ZIP length");
            var chunked = Bytes(new byte[16385]);
            chunked.Content.Headers.ContentLength = null;
            Reject<InvalidDataException>(new Transport(chunked), "oversized body without Content-Length");
            Reject<OperationCanceledException>(new Transport(), "cancel before network", new CancellationToken(true));
            using var stop = new CancellationTokenSource();
            var slow = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new CancelOnRead(stop)) };
            Reject<OperationCanceledException>(new Transport(slow), "cancel during body", stop.Token);
            Console.WriteLine("Application update feed checks passed: " + checks);
        }
    }
}
