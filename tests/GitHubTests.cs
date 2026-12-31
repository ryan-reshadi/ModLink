using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ModLink
{
    // All requests stop at the scripted handler, including redirects and OAuth requests.
    internal static class GitHubTests
    {
        private const string Client = "Iv1.model-client-id";
        private const string Token = "SYNTHETIC_USER_TOKEN";
        private const string Refresh = "SYNTHETIC_REFRESH_TOKEN";
        private const string Repo = "alice/game-night";
        private const string RepoPath = "/repos/" + Repo;
        private const string Project = "{\"full_name\":\"alice/game-night\",\"private\":false,\"description\":\"ModLink pack game-night\"}";
        private const string DeviceCode = "{\"verification_uri\":\"https://github.com/login/device\",\"user_code\":\"CODE-1234\"," +
            "\"device_code\":\"private-device-id\",\"expires_in\":900,\"interval\":6}";
        private static readonly CancellationToken None = CancellationToken.None;

        static int checks;
        private static void Assert(bool condition, string message)
        {
            if (!condition) throw new Exception("GitHub provider test failed: " + message);
            Interlocked.Increment(ref checks);
        }

        private static void Reject<T>(Func<Task> action) where T : Exception
        {
            try { action().GetAwaiter().GetResult(); }
            catch (T error)
            {
                Assert(!error.Message.Contains(Token) && !error.Message.Contains(Refresh), "credential in user-facing error");
                return;
            }
            throw new Exception("Expected provider to reject request with " + typeof(T).Name);
        }

        private sealed class Script : HttpMessageHandler
        {
            private readonly Queue<Func<HttpRequestMessage, byte[], HttpResponseMessage>> steps =
                new Queue<Func<HttpRequestMessage, byte[], HttpResponseMessage>>();
            public readonly List<double> Waits = new List<double>();
            public Task Delay(TimeSpan time, CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                Waits.Add(time.TotalSeconds);
                return Task.CompletedTask;
            }

            public void Expect(string verb, string url, string response, int code = 200, Action<string> inspect = null)
            {
                Enqueue(verb, url, data =>
                {
                    inspect?.Invoke(Encoding.UTF8.GetString(data));
                    return new HttpResponseMessage((HttpStatusCode)code) { Content = new StringContent(response) };
                });
            }

            private void Enqueue(string verb, string url, Func<byte[], HttpResponseMessage> respond)
            {
                bool api = url.StartsWith("/");
                string target = api ? "https://api.github.com" + url : url;
                steps.Enqueue((request, bytes) =>
                {
                    Assert(request.Method.Method == verb && request.RequestUri.AbsoluteUri == target, "expected " + verb + " " + target);
                    var header = request.Headers.Authorization;
                    if (api || request.RequestUri.Host == "uploads.github.com")
                        Assert(header?.Scheme == "Bearer" && header.Parameter == Token, "missing publisher authorization");
                    else Assert(header == null, "publisher authorization in public or OAuth request");
                    return respond(bytes);
                });
            }

            public void Asset(string url, byte[] bytes) => Enqueue("GET", url, data =>
                new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });

            public void Redirect(string url, string target) => Enqueue("GET", url, data =>
                new HttpResponseMessage(HttpStatusCode.Redirect) { Headers = { Location = new Uri(target) } });

            public void Upload(string name, byte[] expected)
            {
                Enqueue("POST", "https://uploads.github.com" + RepoPath + "/releases/41/assets?name=" + name, data =>
                {
                    Assert(data.SequenceEqual(expected), "wrong bytes uploaded for " + name);
                    return new HttpResponseMessage(HttpStatusCode.Created) { Content = new StringContent(
                        "{\"state\":\"uploaded\",\"name\":\"" + name + "\",\"size\":" + data.Length +
                        ",\"digest\":\"sha256:" + Files.Digest(data) + "\"}") };
                });
            }

            public void Draft(string host = "uploads.github.com", int version = 1)
            {
                Expect("POST", RepoPath + "/releases", "{\"draft\":true,\"id\":41,\"tag_name\":\"v" + version + "\",\"upload_url\":\"https://" +
                       host + RepoPath + "/releases/41/assets{?name,label}\"}", 201,
                       body => Assert(body.Contains("\"draft\":true") && body.Contains("\"tag_name\":\"v" + version + "\""), "draft before uploads"));
            }

            public void Done() => Assert(steps.Count == 0, "missing requests: " + steps.Count);

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                Assert(steps.Count > 0, "unexpected request " + request.RequestUri.AbsolutePath);
                var body = request.Content == null ? Array.Empty<byte>() : await request.Content.ReadAsByteArrayAsync();
                return steps.Dequeue()(request, body);
            }
        }

        public static void Run(string root)
        {
            checks=0;
            // Mock handlers never open a TLS stream. Catch accidental legacy CLR defaults too.
            Assert(AppDomain.CurrentDomain.SetupInformation.TargetFrameworkName == ".NETFramework,Version=v4.8",
                "desktop build must declare its .NET Framework runtime target");
            Assert(!AppContext.TryGetSwitch("Switch.System.Net.DontEnableSystemDefaultTlsVersions", out var legacyTls) || !legacyTls,
                "Windows TLS defaults disabled by a legacy compatibility switch");
            Directory.CreateDirectory(root);
            var state = Path.Combine(root, "publisher");
            var release = Path.Combine(root, "release");
            Directory.CreateDirectory(release);
            byte[] rules = Encoding.UTF8.GetBytes("{\"respawn\":true}");
            var first = new PackFile { Path = "config/rules.json", Source = "asset", Size = rules.Length, Sha256 = Files.Digest(rules) };
            var manifest = new Manifest
            {
                Name = "Game Night", PackId = "game-night", Publisher = "Alex", Version = 1,
                Minecraft = "1.20.1", Loader = "forge", LoaderVersion = "47.4.0",
                Files = new List<PackFile> {
                    first, new PackFile { Path = "config/more.json", Size = first.Size, Sha256 = first.Sha256, Source = "asset" },
                    new PackFile { Path = "mods/external.jar", Source = "manual", Size = 1, Sha256 = Files.Key("x") }
                }
            };
            byte[] envelope = Signing.Sign(state, manifest);
            File.WriteAllBytes(Path.Combine(release, "pack.json"), envelope);
            File.WriteAllBytes(Path.Combine(release, first.AssetName), rules);
            File.WriteAllText(Path.Combine(release, "do-not-share.txt"), "not part of the manifest");
            const string auth = "https://github.com/login/oauth/access_token";
            const string login = "https://github.com/login/device/code";
            const string latest = "https://github.com/" + Repo + "/releases/latest/download/pack.json";
            var download = "https://github.com/" + Repo + "/releases/download/v1/" + first.AssetName;
            const string user = "{\"login\":\"alice\"}";
            var fake = new Script();
            using (var git = new GitHub(state, Client, fake, fake.Delay))
            {
                Assert(git.Login == "", "new session");
                Reject<InvalidOperationException>(() => git.PublishAsync("game-night", release, manifest, null, None));
                fake.Expect("POST", login, DeviceCode);
                fake.Expect("POST", auth, "{\"error\":\"access_denied\"}");
                Reject<InvalidOperationException>(() => git.SignInAsync((url, code) => {}, None));
                fake.Expect("POST", login, DeviceCode.Replace("github.com", "unauthorized.example"));
                Reject<InvalidOperationException>(() => git.SignInAsync((url, code) => throw new Exception("unexpected prompt"), None));
                Assert(git.Login == "" && !File.Exists(Path.Combine(state, "github-session.bin")), "declined session");
                fake.Waits.Clear();
                fake.Expect("POST", login, DeviceCode, 200, body => Assert(body == "client_id=" + Client, "device parameters"));
                fake.Expect("POST", auth, "{\"error\":\"authorization_pending\"}");
                fake.Expect("POST", auth, "{\"error\":\"slow_down\"}");
                fake.Expect("POST", auth, "{\"access_token\":\"" + Token + "\",\"refresh_token\":\"" + Refresh + "\",\"expires_in\":60}",
                    200, body => Assert(body.Contains("device_code=private-device-id") && !body.Contains("client_secret"), "device flow"));
                fake.Expect("GET", "/user", user);
                string shown = "";
                var identity = git.SignInAsync((url, code) => shown = url + " " + code, None).GetAwaiter().GetResult();
                Assert(shown == "https://github.com/login/device CODE-1234" && identity == "alice", "user prompt");
                Assert(fake.Waits.SequenceEqual(new[] { 6.0, 6.0, 11.0 }), "honor slow_down");
                var stored = Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(state, "github-session.bin")));
                Assert(!stored.Contains(Token) && !stored.Contains(Refresh), "stored credentials are opaque");
                fake.Done();
            }

            var otherClient = new Script();
            using (var git = new GitHub(state, "another-client", otherClient, otherClient.Delay))
                Assert(git.Login == "", "tokens scoped by app ID");

            fake = new Script();
            using (var git = new GitHub(state, Client, fake, fake.Delay))
            {
                Assert(git.Login == "alice", "restored DPAPI session");
                var log = new List<string>();
                Task<string> Publish() => git.PublishAsync("game-night", release, manifest, log.Add, None);
                fake.Expect("POST", auth, "{\"access_token\":\"" + Token + "\",\"expires_in\":28800}",
                    200, body => Assert(body.Contains("refresh_token=" + Refresh) && !body.Contains("client_secret"), "refresh"));
                fake.Expect("GET", "/user", user);
                fake.Expect("GET", RepoPath, "{}", 404);
                fake.Expect("POST", "/user/repos", Project, 201, body =>
                    Assert(body.Contains("\"private\":false") && body.Contains("\"auto_init\":true") &&
                           body.Contains("\"description\":\"ModLink pack game-night\""), "public repo initialization"));
                fake.Draft();
                fake.Upload(first.AssetName, rules);
                fake.Upload("pack.json", envelope);
                fake.Expect("PATCH", RepoPath + "/releases/41", "{\"draft\":false,\"id\":41,\"tag_name\":\"v1\"}", 200,
                    body => Assert(body.Contains("\"draft\":false") && body.Contains("\"make_latest\":\"true\""), "activate complete release"));
                Assert(Publish().GetAwaiter().GetResult() == Repo, "permanent invite");
                fake.Done();

                fake.Expect("GET", RepoPath, Project);
                fake.Expect("GET", RepoPath + "/releases/latest", "{\"tag_name\":\"v1\"}");
                fake.Asset(latest, envelope);
                Assert(Publish().GetAwaiter().GetResult() == Repo, "identical release is idempotent");
                fake.Expect("GET", RepoPath, Project.Replace("ModLink pack game-night", "An unrelated repository"));
                Reject<InvalidOperationException>(Publish);
                fake.Expect("GET", RepoPath, Project);
                fake.Expect("GET", RepoPath + "/releases/latest", "{}", 404);
                fake.Draft("invalid.example");
                Reject<InvalidDataException>(Publish);
                fake.Expect("GET", RepoPath, Project);
                fake.Expect("GET", RepoPath + "/releases/latest", "{}", 404);
                fake.Draft();
                fake.Expect("POST", "https://uploads.github.com" + RepoPath + "/releases/41/assets?name=" + first.AssetName, Token, 503);
                Reject<IOException>(Publish);
                Assert(log.All(line => !line.Contains(Token) && !line.Contains(Refresh)), "no tokens in progress");
                fake.Done();

                // Publishing a new version must prove identity continuity with the previous release.
                manifest.Version = 2;
                var next = Signing.Sign(state, manifest);
                Reject<InvalidDataException>(Publish);  // Folder still contains the signed first version.
                File.WriteAllBytes(Path.Combine(release, "pack.json"), next);
                fake.Expect("GET", RepoPath, Project);
                fake.Expect("GET", RepoPath + "/releases/latest", "{\"tag_name\":\"v1\"}");
                fake.Asset(latest, Signing.Sign(Path.Combine(root, "other-author"), Signing.Verify(envelope).Manifest));
                Reject<InvalidOperationException>(Publish);
                fake.Expect("GET", RepoPath, Project);
                fake.Expect("GET", RepoPath + "/releases/latest", "{\"tag_name\":\"v1\"}");
                fake.Asset(latest, envelope);
                fake.Draft(version: 2);
                fake.Upload(first.AssetName, rules);
                fake.Upload("pack.json", next);
                fake.Expect("PATCH", RepoPath + "/releases/41", "{\"draft\":false,\"id\":41,\"tag_name\":\"v2\"}", 200);
                Assert(Publish().GetAwaiter().GetResult() == Repo, "unchanged invite after update");
                manifest.Version = 1;
                File.WriteAllBytes(Path.Combine(release, "pack.json"), envelope);
                fake.Expect("GET", RepoPath, Project);
                fake.Expect("GET", RepoPath + "/releases/latest", "{\"tag_name\":\"v2\"}");
                fake.Asset(latest, next);
                Reject<InvalidOperationException>(Publish);
                fake.Done();

                Reject<ArgumentException>(() => git.ReadManifestAsync("owner/../repo", None));
                Reject<ArgumentException>(() => git.PublishAsync("other/repo", release, manifest, null, None));
                var dest = Path.Combine(root, "stage.bin");
                Task Fetch() => git.DownloadAsync(Repo, 1, first, dest, None);
                fake.Redirect(download, "https://attacker.example/wrong");
                Reject<InvalidDataException>(Fetch);
                fake.Asset(download, new byte[rules.Length + 1]);
                Reject<InvalidDataException>(Fetch);
                fake.Asset(download, new byte[rules.Length]);
                Reject<InvalidDataException>(Fetch);
                Assert(!File.Exists(dest), "bad downloads cleaned up");
                fake.Redirect(download, "https://release-assets.githubusercontent.com/example");
                fake.Asset("https://release-assets.githubusercontent.com/example", rules);
                Fetch().GetAwaiter().GetResult();
                Reject<IOException>(Fetch);
                Assert(File.ReadAllBytes(dest).SequenceEqual(rules), "reused destination preserved");
                Reject<InvalidDataException>(() => git.DownloadAsync("", 1, manifest.Files.Last(), dest, None));
                var publisher=Profiles.Custom(Directory.CreateDirectory(Path.Combine(root,"shared-source")).FullName);
                publisher.Minecraft=manifest.Minecraft;publisher.Loader=manifest.Loader;publisher.LoaderVersion=manifest.LoaderVersion;
                string config=Directory.CreateDirectory(Path.Combine(publisher.Root,"config")).FullName;
                for(int i=0;i<32;i++)File.WriteAllText(Path.Combine(config,"shared-"+i+".json"),"{\"i\":"+i+"}");
                var selected=Publisher.Restore(Profiles.Inventory(publisher),null);
                selected.ForEach(s=>s.Include=true);
                var grouped=Publisher.Prepare(publisher,"game-night","Game Night","Alex",3,"",selected,None);
                string folder=Publisher.Export(state,publisher,grouped,root,None);
                var physical=AssetBlocks.Physical(grouped).Single();
                var body=File.ReadAllBytes(Path.Combine(folder,physical.AssetName));
                var packet=File.ReadAllBytes(Path.Combine(folder,"pack.json"));
                fake.Expect("GET",RepoPath,Project);
                fake.Expect("GET",RepoPath+"/releases/latest","{\"tag_name\":\"v2\"}");
                fake.Asset(latest,next);
                fake.Draft(version:3);
                fake.Upload(physical.AssetName,body);
                fake.Upload("pack.json",packet);
                fake.Expect("PATCH", RepoPath + "/releases/41", "{\"draft\":false,\"id\":41,\"tag_name\":\"v3\"}");
                Assert(git.PublishAsync("game-night",folder,grouped,null,None).GetAwaiter().GetResult()==Repo,"grouped upload");
                fake.Asset(latest,packet);
                var remote=Signing.Verify(git.ReadManifestAsync(Repo,None).GetAwaiter().GetResult());
                fake.Asset("https://github.com/"+Repo+"/releases/download/v3/"+physical.AssetName,body);
                var subscriber=Profiles.Custom(Directory.CreateDirectory(Path.Combine(root,"shared-target")).FullName);
                subscriber.Minecraft=manifest.Minecraft;subscriber.Loader=manifest.Loader;subscriber.LoaderVersion=manifest.LoaderVersion;
                Sync.Apply(state,subscriber,remote,Sync.Preview(state,subscriber,remote),
                    (f,d)=>git.DownloadAsync(Repo,3,f,d,None).GetAwaiter().GetResult(),null);
                Assert(Sync.Preview(state,subscriber,remote).Changes==0,"anonymous grouped install");
                git.SignOut();
                Assert(git.Login == "" && !File.Exists(Path.Combine(state,"github-session.bin")), "sign out");
                fake.Done();
            }
            fake = new Script();
            using (var git = new GitHub(state, "", fake, fake.Delay))
            {
                fake.Asset(latest, Encoding.UTF8.GetBytes("{}"));
                Reject<InvalidDataException>(() => git.ReadManifestAsync(Repo, None));
                fake.Asset(latest, envelope);
                Assert(git.ReadManifestAsync(Repo, None).GetAwaiter().GetResult().SequenceEqual(envelope), "public invite without app ID");
                var mod = new PackFile { Path = "mods/example.jar", Source = "modrinth", Url = "https://cdn.modrinth.com/data/abc/versions/key/app.jar",
                                         Size = first.Size, Sha256 = first.Sha256 };
                fake.Asset(mod.Url, rules);
                git.DownloadAsync("", 1, mod, Path.Combine(root, "mod.bin"), None).GetAwaiter().GetResult();
                mod.Url = "https://cdn.modrinth.com.example/data/no";
                Reject<InvalidDataException>(() => git.DownloadAsync("", 1, mod, destination: "", token: None));
                fake.Done();
            }
            Console.WriteLine("GitHub simulated HTTP checks passed: "+checks);
        }
    }
}
