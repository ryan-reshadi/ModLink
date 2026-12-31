using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace ModLink
{
    /// <summary>
    /// A publisher authenticates on their own computer. A player only makes anonymous
    /// requests, even when the same process is currently signed in as a publisher.
    /// </summary>
    public sealed class GitHub : IDisposable
    {
        private const string Api = "https://api.github.com";
        private const string Device = "https://github.com/login/device";
        private const string Exchange = "https://github.com/login/oauth/access_token";
        private readonly string stateFile;
        private readonly string clientId;
        private readonly HttpClient http;
        private readonly Func<TimeSpan, CancellationToken, Task> delay;
        private Session session;

        public string Login => session?.Login ?? "";

        public GitHub(string stateRoot, string clientId) : this(stateRoot, clientId,
            new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }, Task.Delay) { }

        internal GitHub(string stateRoot, string clientId, HttpMessageHandler handler,
                        Func<TimeSpan, CancellationToken, Task> delay)
        {
            this.clientId = (clientId ?? "").Trim();
            this.delay = delay;
            stateFile = Path.Combine(Path.GetFullPath(stateRoot), "github-session.bin");
            http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("ModLink-Desktop/1.0");
            if (this.clientId.Length != 0 && File.Exists(stateFile))
            {
                try
                {
                    var data = ProtectedData.Unprotect(ReadSmallFile(stateFile, 65536), Entropy, DataProtectionScope.CurrentUser);
                    var saved = Decode<Session>(data);
                    if (ValidOwner(saved?.Login) && !string.IsNullOrEmpty(saved.AccessToken)) session = saved;
                }
                catch (Exception e) when (e is CryptographicException || e is IOException ||
                                          e is UnauthorizedAccessException || e is InvalidDataException)
                {
                    // Another Windows account, changed client ID or missing state. Allow fresh sign-in.
                }
            }
        }

        public void Dispose() => http.Dispose();

        // Keep the session local and tied to both this Windows user and this GitHub App.
        private byte[] Entropy => Encoding.UTF8.GetBytes("ModLink/GitHub/v1/" + clientId);

        [DataContract]
        private sealed class Session
        {
            [DataMember] public string Login { get; set; }
            [DataMember] public string AccessToken { get; set; }
            [DataMember] public string RefreshToken { get; set; }
            [DataMember] public long ExpiryUtc { get; set; }
        }

        private void Save(Session value)
        {
            byte[] encrypted = ProtectedData.Protect(Encode(value), Entropy, DataProtectionScope.CurrentUser);
            Files.AtomicWrite(stateFile, encrypted);
            session = value;
        }

        public void SignOut()
        {
            session = null;
            if (File.Exists(stateFile)) File.Delete(stateFile);
        }

        private static bool ValidOwner(string owner) =>
            Regex.IsMatch(owner ?? "", @"\A[A-Za-z0-9](?:[A-Za-z0-9-]{0,37}[A-Za-z0-9])?\z");

        private static bool ValidRepo(string repo) =>
            Regex.IsMatch(repo ?? "", @"\A[A-Za-z0-9][A-Za-z0-9_.-]{0,99}\z") &&
            !repo.EndsWith(".", StringComparison.Ordinal) && !repo.EndsWith(".git", StringComparison.OrdinalIgnoreCase);

        private static string Repository(string invite)
        {
            var parts = (invite ?? "").Trim().Split('/');
            if (parts.Length != 2 || !ValidOwner(parts[0]) || !ValidRepo(parts[1]))
                throw new ArgumentException("Enter a GitHub invite in the form owner/repository.");
            return parts[0] + "/" + parts[1];
        }

        // Lowercase properties correspond to GitHub's wire names. Deserialize only the fields we need.
        [DataContract]
        private sealed class Reply
        {
            [DataMember] public string login { get; set; }
            [DataMember] public string device_code { get; set; }
            [DataMember] public string user_code { get; set; }
            [DataMember] public string verification_uri { get; set; }
            [DataMember] public int interval { get; set; }
            [DataMember] public int expires_in { get; set; }
            [DataMember] public string error { get; set; }
            [DataMember] public string access_token { get; set; }
            [DataMember] public string refresh_token { get; set; }
            [DataMember] public string full_name { get; set; }
            [DataMember] public string description { get; set; }
            [DataMember] public bool? @private { get; set; }
            [DataMember] public bool archived { get; set; }
            [DataMember] public long id { get; set; }
            [DataMember] public string tag_name { get; set; }
            [DataMember] public string upload_url { get; set; }
            [DataMember] public bool? draft { get; set; }
            [DataMember] public string state { get; set; }
            [DataMember] public string name { get; set; }
            [DataMember] public long? size { get; set; }
            [DataMember] public string digest { get; set; }
        }

        private static DataContractJsonSerializer Serializer(Type type) =>
            new DataContractJsonSerializer(type, new DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true });

        private static byte[] Encode<T>(T value)
        {
            using (var buffer = new MemoryStream())
            {
                Serializer(typeof(T)).WriteObject(buffer, value);
                return buffer.ToArray();
            }
        }

        private static T Decode<T>(byte[] bytes)
        {
            try
            {
                using (var buffer = new MemoryStream(bytes))
                    return (T)Serializer(typeof(T)).ReadObject(buffer);
            }
            catch (System.Runtime.Serialization.SerializationException)
            {
                throw new InvalidDataException("Invalid GitHub response or saved session.");
            }
        }

        private static HttpContent Body(byte[] data, string type)
        {
            var result = new ByteArrayContent(data);
            result.Headers.ContentType = new MediaTypeHeaderValue(type);
            return result;
        }

        private static HttpContent JsonBody(Dictionary<string, object> values) => Body(Encode(values), "application/json");

        private static IOException HttpFailure(HttpStatusCode code)
        {
            // Response text may contain private account information or a signed URL.
            var message = code == HttpStatusCode.Unauthorized ? "Sign in to GitHub again."
                : code == HttpStatusCode.Forbidden ? "Check app installation, permissions and rate limits."
                : code == HttpStatusCode.NotFound ? "Check the invite, published release and repository access."
                : (int)code == 422 ? "Check the repository name, tag and any unfinished GitHub drafts."
                : (int)code == 429 ? "The provider rate limit was reached. Try again later."
                : "Please try again or check the provider status.";
            return new IOException("Provider returned HTTP " + (int)code + ". " + message);
        }

        private async Task<Reply> Request(HttpMethod method, string url, HttpContent content,
                                         string bearer, CancellationToken token, bool allow404 = false)
        {
            using (var request = new HttpRequestMessage(method, url) { Content = content })
            using (var limit = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                var uri = request.RequestUri;
                bool api = uri.Host == "api.github.com" || uri.Host == "uploads.github.com";
                if (!uri.IsDefaultPort || uri.Scheme != "https" || uri.UserInfo.Length != 0 ||
                    (!api && (bearer != null || (url != Device + "/code" && url != Exchange))))
                    throw new InvalidDataException("Unexpected GitHub endpoint.");
                request.Headers.Accept.ParseAdd(api ? "application/vnd.github+json" : "application/json");
                if (api) request.Headers.Add("X-GitHub-Api-Version", "2026-03-10");
                if (bearer != null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);

                limit.CancelAfter(TimeSpan.FromMinutes(uri.Host == "uploads.github.com" ? 30 : 2));
                using (var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token)
                                                .ConfigureAwait(false))
                {
                    if (allow404 && response.StatusCode == HttpStatusCode.NotFound) return null;
                    if (!response.IsSuccessStatusCode) throw HttpFailure(response.StatusCode);
                    if (response.StatusCode == HttpStatusCode.NoContent) return new Reply();
                    using (var target = new MemoryStream())
                    {
                        await CopyBounded(response.Content, target, 8 * 1024 * 1024, limit.Token).ConfigureAwait(false);
                        return Decode<Reply>(target.ToArray()) ?? throw new InvalidDataException("Empty GitHub response.");
                    }
                }
            }
        }

        private static async Task CopyBounded(HttpContent content, Stream output, long maxBytes, CancellationToken token)
        {
            if (content == null || content.Headers.ContentLength > maxBytes)
                throw new InvalidDataException("Download exceeds the allowed size or is missing.");
            using (var input = await content.ReadAsStreamAsync().ConfigureAwait(false))
            using (token.Register(input.Dispose))
            {
                var block = new byte[64 * 1024];
                int read;
                while ((read = await input.ReadAsync(block, 0, block.Length, token).ConfigureAwait(false)) != 0)
                {
                    if (read > maxBytes) throw new InvalidDataException("Download exceeds the allowed size.");
                    maxBytes -= read;
                    await output.WriteAsync(block, 0, read, token).ConfigureAwait(false);
                }
                token.ThrowIfCancellationRequested();
            }
        }

        private static byte[] ReadSmallFile(string path, long maxBytes)
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("A linked file cannot be used for publishing.");
            using (var file = File.OpenRead(path))
            using (var reader = new BinaryReader(file))
            {
                if (file.Length > maxBytes) throw new InvalidDataException("File exceeds the allowed size.");
                return reader.ReadBytes(checked((int)file.Length));
            }
        }

        public async Task<string> SignInAsync(Action<string, string> prompt, CancellationToken token)
        {
            if (!Regex.IsMatch(clientId, @"\A[A-Za-z0-9._-]{6,100}\z"))
                throw new InvalidOperationException("Set the public GitHub App client ID before signing in.");

            var code = await Request(HttpMethod.Post, Device + "/code",
                new FormUrlEncodedContent(new Dictionary<string, string> { ["client_id"] = clientId }),
                null, token).ConfigureAwait(false);
            if (code.verification_uri != Device || string.IsNullOrEmpty(code.device_code) ||
                !Regex.IsMatch(code.user_code ?? "", @"\A[A-Za-z0-9]{4}-[A-Za-z0-9]{4}\z") ||
                code.expires_in <= 0 || code.expires_in > 3600)
                throw new InvalidOperationException("Check the client ID and enable device flow for the GitHub App.");
            var elapsed = Stopwatch.StartNew();
            prompt(Device, code.user_code);
            var interval = Math.Max(5, code.interval);
            while (elapsed.Elapsed.TotalSeconds + interval < code.expires_in)
            {
                await delay(TimeSpan.FromSeconds(interval), token).ConfigureAwait(false);
                var reply = await Request(HttpMethod.Post, Exchange, new FormUrlEncodedContent(
                    new Dictionary<string, string>
                    {
                        ["client_id"] = clientId, ["device_code"] = code.device_code,
                        ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code"
                    }), null, token).ConfigureAwait(false);
                if (reply.error == "authorization_pending") continue;
                if (reply.error == "slow_down") { interval += 5; continue; }
                if (reply.error == "expired_token") break;
                if (reply.error == "access_denied") throw new InvalidOperationException("GitHub sign-in was declined.");
                var value = await ReadIdentity(reply, token).ConfigureAwait(false);
                Save(value);
                return value.Login;
            }
            throw new TimeoutException("GitHub sign-in expired. Start sign-in again for a new code.");
        }

        private async Task<Session> ReadIdentity(Reply grant, CancellationToken token)
        {
            if (!string.IsNullOrEmpty(grant.error) || string.IsNullOrEmpty(grant.access_token))
                throw new InvalidOperationException("GitHub authorization failed. Sign in again.");
            var user = await Request(HttpMethod.Get, Api + "/user", null, grant.access_token, token).ConfigureAwait(false);
            if (!ValidOwner(user.login)) throw new InvalidDataException("Invalid GitHub account.");
            return new Session
            {
                Login = user.login, AccessToken = grant.access_token, RefreshToken = grant.refresh_token,
                ExpiryUtc = grant.expires_in > 0 ? DateTime.UtcNow.AddSeconds(grant.expires_in).Ticks : long.MaxValue
            };
        }

        private async Task<Session> ActiveSession(CancellationToken token)
        {
            var current = session ?? throw new InvalidOperationException("Sign in to GitHub to publish.");
            if (current.ExpiryUtc > DateTime.UtcNow.AddMinutes(3).Ticks) return current;
            if (string.IsNullOrEmpty(current.RefreshToken))
                throw new InvalidOperationException("GitHub authorization expired. Sign in again.");
            var reply = await Request(HttpMethod.Post, Exchange, new FormUrlEncodedContent(
                new Dictionary<string, string> { ["client_id"] = clientId, ["grant_type"] = "refresh_token",
                                                  ["refresh_token"] = current.RefreshToken }), null, token).ConfigureAwait(false);
            var refreshed = await ReadIdentity(reply, token).ConfigureAwait(false);
            if (!string.Equals(current.Login, refreshed.Login, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("GitHub account changed. Sign in again.");
            Save(refreshed);
            return refreshed;
        }

        // The manifest is the only mutable URL. Assets use the reviewed version, even
        // when another release arrives between preview and apply.
        private static string Tag(int version) => "v" + version.ToString(CultureInfo.InvariantCulture);

        private async Task Download(string url, Stream destination, long maxBytes, CancellationToken token)
        {
            bool modrinth = new Uri(url).Host == "cdn.modrinth.com";
            var uri = new Uri(url);
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                deadline.CancelAfter(TimeSpan.FromMinutes(maxBytes <= Policy.MaxManifest ? 2 : 30));
                for (int hop = 0; hop < 5; hop++)
                {
                    bool allowed = modrinth ? Policy.ValidUrl("modrinth", uri.AbsoluteUri)
                        : uri.Host == "github.com" || uri.Host == "release-assets.githubusercontent.com" ||
                          uri.Host == "objects.githubusercontent.com";
                    if (!allowed || uri.Scheme != "https" || !uri.IsDefaultPort || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0)
                        throw new InvalidDataException("Unexpected release download host.");
                    using (var request = new HttpRequestMessage(HttpMethod.Get, uri))
                    using (var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token)
                                                    .ConfigureAwait(false))
                    {
                        int status = (int)response.StatusCode;
                        if ((status == 301 || status == 302 || status == 303 || status == 307 || status == 308) &&
                            response.Headers.Location != null)
                        {
                            uri = new Uri(uri, response.Headers.Location);
                            continue;
                        }
                        if (status != 200) throw HttpFailure(response.StatusCode);
                        await CopyBounded(response.Content, destination, maxBytes, deadline.Token).ConfigureAwait(false);
                        return;
                    }
                }
            }
            throw new IOException("Too many redirects when downloading a release file.");
        }

        public async Task<byte[]> ReadManifestAsync(string invite, CancellationToken token)
        {
            var url = "https://github.com/" + Repository(invite) + "/releases/latest/download/pack.json";
            using (var output = new MemoryStream())
            {
                await Download(url, output, Policy.MaxManifest, token).ConfigureAwait(false);
                byte[] bytes = output.ToArray();
                Signing.Verify(bytes);
                return bytes;
            }
        }

        public async Task DownloadAsync(string invite, int version, PackFile file, string destination, CancellationToken token)
        {
            if (file == null || file.Size < 0 || file.Size > Policy.MaxFile || version < 1 ||
                !Regex.IsMatch(file.Sha256 ?? "", @"\A[0-9a-f]{64}\z") || !Policy.ValidUrl(file.Source, file.Url))
                throw new InvalidDataException("Invalid release file.");
            string url;
            if (file.Source == "asset")
                url = "https://github.com/" + Repository(invite) + "/releases/download/" + Tag(version) + "/" + file.AssetName;
            else if (file.Source == "modrinth") url = file.Url;
            else throw new InvalidDataException("This file needs a manual download.");

            Policy.RejectLinks(destination);
            bool created = false;
            try
            {
                using (var output = File.Open(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    created = true;
                    await Download(url, output, file.Size, token).ConfigureAwait(false);
                    if (output.Length != file.Size) throw new InvalidDataException("Incomplete download.");
                }
                if (Files.Hash(destination) != file.Sha256)
                    throw new InvalidDataException("The downloaded file does not match the signed release.");
            }
            catch
            {
                if (created) File.Delete(destination);
                throw;
            }
        }

        private async Task Upload(string endpoint, string name, string hash, long size, HttpContent content,
                                  string bearer, CancellationToken token)
        {
            using (content)
            {
                var response = await Request(HttpMethod.Post, endpoint + "?name=" + Uri.EscapeDataString(name),
                                             content, bearer, token).ConfigureAwait(false);
                if (response.name != name || response.state != "uploaded" || response.size != size ||
                    (!string.IsNullOrEmpty(response.digest) && response.digest != "sha256:" + hash))
                    throw new InvalidDataException("GitHub did not confirm the expected release asset.");
            }
        }

        private async Task<bool> CheckRepository(string invite, string bearer, Release release, CancellationToken token)
        {
            string path = Api + "/repos/" + invite;
            string description = "ModLink pack " + release.Manifest.PackId;
            var repo = await Request(HttpMethod.Get, path, null, bearer, token, true).ConfigureAwait(false);
            bool fresh = repo == null;
            if (fresh)
            {
                var create = JsonBody(new Dictionary<string, object>
                {
                    ["name"] = invite.Split('/')[1], ["description"] = description,
                    ["private"] = false, ["auto_init"] = true
                });
                repo = await Request(HttpMethod.Post, Api + "/user/repos", create, bearer, token).ConfigureAwait(false);
            }
            if (!string.Equals(repo.full_name, invite, StringComparison.OrdinalIgnoreCase) ||
                repo.description != description || repo.@private != false || repo.archived)
                throw new InvalidOperationException("Choose a new repository name. This repository is not the public ModLink repository for this pack.");

            if (fresh) return true;
            var latest = await Request(HttpMethod.Get, path + "/releases/latest", null, bearer, token, true).ConfigureAwait(false);
            if (latest == null) return true;
            var previous = Signing.Verify(await ReadManifestAsync(invite, token).ConfigureAwait(false));
            if (previous.Fingerprint != release.Fingerprint || previous.Manifest.PackId != release.Manifest.PackId ||
                latest.tag_name != Tag(previous.Manifest.Version))
                throw new InvalidOperationException("The published pack or publisher key changed. Check the repository and signing key.");
            if (previous.Digest == release.Digest) return false;
            if (previous.Manifest.Version >= release.Manifest.Version)
                throw new InvalidOperationException("Publish a version newer than the latest GitHub release.");
            return true;
        }

        public async Task<string> PublishAsync(string repo, string releaseFolder, Manifest manifest,
                                               Action<string> log, CancellationToken token)
        {
            if (!ValidRepo(repo)) throw new ArgumentException("Enter a repository name without the owner, spaces or slashes.");
            Policy.RejectLinks(releaseFolder);
            var envelope = ReadSmallFile(Path.Combine(releaseFolder, "pack.json"), Policy.MaxManifest);
            var release = Signing.Verify(envelope);
            if (manifest == null || !Json.Encode(manifest).SequenceEqual(Json.Encode(release.Manifest)))
                throw new InvalidDataException("The selected release changed. Review it again.");
            var pack = release.Manifest;
            var assets = pack.Files.Where(f => f.Source == "asset").GroupBy(f => f.Sha256)
                             .Select(g => g.First()).ToList();
            if (assets.Count > 999) throw new InvalidDataException("GitHub supports at most 999 unique shared files plus the manifest in each release.");
            token.ThrowIfCancellationRequested();
            var author = await ActiveSession(token).ConfigureAwait(false);
            var invite = Repository(author.Login + "/" + repo);
            log?.Invoke("Checking public repository " + invite);
            if (!await CheckRepository(invite, author.AccessToken, release, token).ConfigureAwait(false))
            {
                log?.Invoke("This release is already published.");
                return invite;
            }

            var releases = Api + "/repos/" + invite + "/releases";
            string tag = Tag(pack.Version);
            var draft = await Request(HttpMethod.Post, releases, JsonBody(new Dictionary<string, object>
            {
                ["tag_name"] = tag, ["name"] = pack.Name + " " + tag, ["body"] = pack.Notes ?? "",
                ["draft"] = true, ["prerelease"] = false
            }), author.AccessToken, token).ConfigureAwait(false);
            if (draft.id <= 0 || draft.draft != true || draft.tag_name != tag)
                throw new InvalidDataException("GitHub did not return the expected draft.");
            string suffix = "/repos/" + invite + "/releases/" + draft.id.ToString(CultureInfo.InvariantCulture);
            string endpoint = "https://uploads.github.com" + suffix + "/assets";
            if (!string.Equals(draft.upload_url?.Split('{')[0], endpoint, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Unexpected GitHub upload destination. The draft was left unpublished.");

            int count = 0;
            try
            {
                foreach (var file in assets)
                {
                    token.ThrowIfCancellationRequested();
                    log?.Invoke("Uploading " + (++count) + " of " + assets.Count + " shared files");
                    var source = Path.Combine(releaseFolder, file.AssetName);
                    Policy.RejectLinks(source);
                    using (var input = File.OpenRead(source))
                    using (var sha = SHA256.Create())
                    {
                        if (input.Length != file.Size || Files.Hex(sha.ComputeHash(input)) != file.Sha256)
                            throw new InvalidDataException("Release content changed. Rebuild the release.");
                        input.Position = 0;
                        var content = new StreamContent(input);
                        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                        content.Headers.ContentLength = file.Size;
                        await Upload(endpoint, file.AssetName, file.Sha256, file.Size, content, author.AccessToken, token)
                            .ConfigureAwait(false);
                    }
                    // GitHub recommends pacing mutating requests to avoid secondary rate limits.
                    await delay(TimeSpan.FromSeconds(1), token).ConfigureAwait(false);
                }
                log?.Invoke("Uploading signed manifest");
                await Upload(endpoint, "pack.json", Files.Digest(envelope), envelope.Length,
                             Body(envelope, "application/json"), author.AccessToken, token).ConfigureAwait(false);
            }
            catch
            {
                log?.Invoke("Upload incomplete. Review the unpublished " + tag + " draft on GitHub before retrying.");
                throw;
            }
            var published = await Request(new HttpMethod("PATCH"), Api + suffix, JsonBody(new Dictionary<string, object>
            {
                ["draft"] = false, ["make_latest"] = "true"
            }), author.AccessToken, token).ConfigureAwait(false);
            if (published.id != draft.id || published.draft != false || published.tag_name != tag)
                throw new InvalidDataException("Could not confirm publication. Review your release on GitHub.");
            log?.Invoke("Published " + invite + " " + tag);
            return invite;
        }
    }
}
