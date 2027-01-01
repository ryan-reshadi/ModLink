using System;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Runtime.Serialization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace ModLink
{
    internal sealed class AppUpdate
    {
        internal Version Version { get; set; }
        internal byte[] Executable { get; set; }
    }

    // App updates have their own pinned signing key. No pack, invite, profile,
    // publisher credential or downloaded metadata can supply a download URL.
    internal sealed partial class UpdateFeed : IDisposable
    {
        const string Releases = "https://github.com/ryan-reshadi/ModLink/releases/";
        const string Metadata = "ModLink-update.json", Archive = "ModLink-portable.zip";
        const int MaxMetadata = 16 * 1024, MaxArchive = 4 * 1024 * 1024, MaxExe = 8 * 1024 * 1024;
        readonly HttpClient http;
        readonly byte[] modulus;

        [DataContract]
        sealed class Notice
        {
            [DataMember(IsRequired=true)] public string Version { get; set; }
            [DataMember(IsRequired=true)] public string ZipSha256 { get; set; }
            [DataMember(IsRequired=true)] public string ExeSha256 { get; set; }
            [DataMember(IsRequired=true)] public string Signature { get; set; }
        }

        internal UpdateFeed(string publicModulus) : this(publicModulus, new HttpClientHandler {
            AllowAutoRedirect = false, UseCookies = false, UseDefaultCredentials = false
        }) { }

        internal UpdateFeed(string publicModulus, HttpMessageHandler transport)
        {
            modulus = Convert.FromBase64String(publicModulus);
            if (modulus.Length != 384 || modulus[0] < 128)
                throw new InvalidDataException("Invalid ModLink release key.");
            http = new HttpClient(transport) { Timeout = Timeout.InfiniteTimeSpan };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("ModLink-Updater/1.0");
        }

        public void Dispose() => http.Dispose();

        internal async Task<AppUpdate> CheckAsync(Version current, CancellationToken token)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(45));
            var ct = timeout.Token;
            var data = await DownloadAsync(Releases + "latest/download/" + Metadata, MaxMetadata, true, ct)
                .ConfigureAwait(false);
            if (data == null) return null;
            var notice = Json.Decode<Notice>(data);
            var next = Verify(notice);
            if (next <= new Version(current.Major, current.Minor, Math.Max(0, current.Build))) return null;

            // Pin both the asset version and its bytes even if Latest changes mid-check.
            var archive = await DownloadAsync(Releases + "download/v" + notice.Version + "/" + Archive, MaxArchive, false, ct)
                .ConfigureAwait(false);
            if (Files.Digest(archive) != notice.ZipSha256)
                throw new InvalidDataException("The ModLink download failed verification.");
            using var zip = new ZipArchive(new MemoryStream(archive, false), ZipArchiveMode.Read);
            if (zip.Entries.Count != 1 || zip.Entries[0].FullName != "ModLink.exe")
                throw new InvalidDataException("Unexpected ModLink archive contents.");
            var entry = zip.Entries[0];
            if (entry.Length <= 0 || entry.Length > MaxExe)
                throw new InvalidDataException("Invalid ModLink executable size.");
            using var input = entry.Open();
            var exe = await ReadAsync(input, entry.Length, entry.Length, ct).ConfigureAwait(false);
            if (Files.Digest(exe) != notice.ExeSha256)
                throw new InvalidDataException("The ModLink executable failed verification.");
            ct.ThrowIfCancellationRequested();
            return new AppUpdate { Version = next, Executable = exe };
        }

        Version Verify(Notice notice)
        {
            const string hash = @"\A[a-f0-9]{64}\z";
            if (notice == null || !Version.TryParse(notice.Version, out var version) ||
                version.Build < 0 || version.Revision != -1 || version.ToString(3) != notice.Version ||
                !Regex.IsMatch(notice.ZipSha256 ?? "", hash) || !Regex.IsMatch(notice.ExeSha256 ?? "", hash) ||
                !Regex.IsMatch(notice.Signature ?? "", @"\A[A-Za-z0-9+/]{512}\z"))
                throw new InvalidDataException("Invalid ModLink update information.");

            var message = Encoding.UTF8.GetBytes("ModLink Windows update v1\n" + notice.Version + "\n" +
                notice.ZipSha256 + "\n" + notice.ExeSha256 + "\n");
            using var key = new RSACng();
            key.ImportParameters(new RSAParameters { Modulus = modulus, Exponent = new byte[] { 1, 0, 1 } });
            if (!key.VerifyData(message, Convert.FromBase64String(notice.Signature),
                HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
                throw new InvalidDataException("Invalid ModLink update signature.");
            return version;
        }

        async Task<byte[]> DownloadAsync(string address, int limit, bool metadata, CancellationToken ct)
        {
            var uri = new Uri(address);
            for (int hop = 0; hop < 5; ++hop)
            {
                ct.ThrowIfCancellationRequested();
                bool official = uri.Host == "github.com" &&
                    (uri.AbsoluteUri == address || (metadata &&
                        uri.AbsoluteUri.StartsWith(Releases + "download/", StringComparison.Ordinal) &&
                        uri.AbsoluteUri.EndsWith("/" + Metadata, StringComparison.Ordinal)));
                if (uri.Scheme != "https" || !uri.IsDefaultPort || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 ||
                    (!official && uri.Host != "release-assets.githubusercontent.com" && uri.Host != "objects.githubusercontent.com"))
                    throw new InvalidDataException("Unexpected ModLink download location.");
                using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                int status = (int)response.StatusCode;
                if ((status == 301 || status == 302 || status == 303 || status == 307 || status == 308) &&
                    response.Headers.Location != null)
                {
                    uri = new Uri(uri, response.Headers.Location);
                    continue;
                }
                if (metadata && response.StatusCode == HttpStatusCode.NotFound) return null;
                if (status != 200 || response.Content == null)
                    throw new IOException("ModLink update request failed (HTTP " + status + ").");
                var length = response.Content.Headers.ContentLength;
                if (length > limit) throw new InvalidDataException("ModLink update exceeds the size limit.");
                // On .NET Framework the response body outlives the request timeout.
                using var cancelBody = ct.Register(response.Dispose);
                try
                {
                    using var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
                    return await ReadAsync(stream, limit, length, ct).ConfigureAwait(false);
                }
                catch (Exception) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
            }
            throw new IOException("Too many ModLink download redirects.");
        }

        static async Task<byte[]> ReadAsync(Stream input, long limit, long? expected, CancellationToken ct)
        {
            using var output = new MemoryStream();
            var buffer = new byte[32768];
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                int read = await input.ReadAsync(buffer, 0, buffer.Length, ct).ConfigureAwait(false);
                if (read == 0) break;
                if (output.Length + read > limit) throw new InvalidDataException("ModLink update exceeds the size limit.");
                output.Write(buffer, 0, read);
            }
            ct.ThrowIfCancellationRequested();
            if (output.Length == 0 || (expected.HasValue && output.Length != expected.Value))
                throw new InvalidDataException("Incomplete ModLink update.");
            return output.ToArray();
        }
    }
}
