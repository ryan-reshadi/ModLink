using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace ModLink
{
    // The API receives only content hashes. Never send a file path or the JAR itself.
    public static class Modrinth
    {
        const string Endpoint = "https://api.modrinth.com/v2/version_files";
        internal const int BatchSize = 50, ResponseLimit = 4194304;

        public static Task<Dictionary<string, string>> ResolveAsync(Profile profile, List<Candidate> selectedMods,
            CancellationToken token) => ResolveAsync(profile, selectedMods, token,
                new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });

        internal static async Task<Dictionary<string, string>> ResolveAsync(Profile profile, List<Candidate> selectedMods,
            CancellationToken token, HttpMessageHandler transport)
        {
            using var client = new HttpClient(transport) {
                Timeout = TimeSpan.FromSeconds(45), MaxResponseContentBufferSize = ResponseLimit
            };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("ModLink-Desktop/1.0");
            var byHash = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            var sizes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            long total = 0;
            foreach (var mod in selectedMods)
            {
                token.ThrowIfCancellationRequested();
                if (!mod.Path.StartsWith("mods/", StringComparison.OrdinalIgnoreCase) ||
                    !mod.Path.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Only mod JARs can be matched on Modrinth.");
                var path = Policy.Destination(profile.Root, mod.Path);
                using var stream = File.OpenRead(path);
                if (stream.Length > Policy.MaxFile || (total += stream.Length) > Policy.MaxTotal)
                    throw new InvalidDataException("The selected files exceed the release size limit.");
                using var hash = SHA512.Create();
                var key = Files.Hex(hash.ComputeHash(stream));
                stream.Position=0;
                using var sha=SHA256.Create();
                string matched=Files.Hex(sha.ComputeHash(stream));
                if(mod.MatchedHash!=null && mod.MatchedHash!=matched)
                    throw new IOException("The mod changed since scanning. Scan the profile again.");
                mod.MatchedHash=matched;
                sizes[key]=stream.Length;
                if (!byHash.TryGetValue(key, out var paths)) byHash.Add(key, paths = new List<string>());
                paths.Add(mod.Path);
            }

            var serializer = new JavaScriptSerializer { MaxJsonLength = ResponseLimit, RecursionLimit = 32 };
            string[] keys = byHash.Keys.ToArray();
            for (int index = 0; index < keys.Length; index += BatchSize)
            {
                token.ThrowIfCancellationRequested();
                var hashes = keys.Skip(index).Take(BatchSize).ToArray();
                var body = serializer.Serialize(new { hashes, algorithm = "sha512" });
                using var content = new StringContent(body, Encoding.UTF8, "application/json");
                using var response = await client.PostAsync(Endpoint, content, token).ConfigureAwait(false);
                if ((int)response.StatusCode == 429)
                    throw new HttpRequestException("Modrinth is rate limiting requests. Wait before checking again.");
                response.EnsureSuccessStatusCode();
                string json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                object parsed;
                try { parsed=serializer.DeserializeObject(json); }
                catch(Exception e) when(e is ArgumentException || e is InvalidOperationException || e is FormatException)
                { throw new HttpRequestException("Unexpected response from Modrinth.",e); }
                if (!(parsed is Dictionary<string, object> versions))
                    throw new HttpRequestException("Unexpected response from Modrinth.");
                foreach (string key in hashes)
                {
                    if (!versions.TryGetValue(key, out var value) || !(value is Dictionary<string, object> version) ||
                        !version.TryGetValue("files", out var files) || !(files is object[] variants)) continue;
                    // One version can include more than one JAR. Never substitute its primary file.
                    foreach (var file in variants.OfType<Dictionary<string, object>>())
                    {
                        if (!file.TryGetValue("hashes", out var data) || !(data is Dictionary<string, object> sums) ||
                            !sums.TryGetValue("sha512", out var digest) ||
                            !string.Equals(digest as string, key, StringComparison.OrdinalIgnoreCase) ||
                            (file.TryGetValue("size",out var size) && !Equals(size,(int)sizes[key]) && !Equals(size,sizes[key])) ||
                            !file.TryGetValue("url", out var url) || !Policy.ValidUrl("modrinth", url as string)) continue;
                        foreach (var path in byHash[key]) result[path] = (string)url;
                        break;
                    }
                }
            }
            return result;
        }
    }
}
