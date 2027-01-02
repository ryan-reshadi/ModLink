using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace ModLink
{
    public static class Distribution
    {
        // Only look up selected, hash-verified CurseForge files. Unlisted mods
        // require the creator's explicit "Match on Modrinth" action.
        public static Task<string> ResolveAsync(Profile profile,Manifest manifest,CancellationToken token) =>
            ResolveAsync(profile,manifest,token,null);

        internal static async Task<string> ResolveAsync(Profile profile,Manifest manifest,CancellationToken token,
            HttpMessageHandler transport)
        {
            token.ThrowIfCancellationRequested();
            Policy.Validate(manifest);
            var mods=manifest.Files.Where(f=>f.Source=="manual" && f.CurseForge!=null &&
                f.Path.EndsWith(".jar",StringComparison.OrdinalIgnoreCase))
                .Select(f=>new Candidate { Path=f.Path, Size=f.Size, MatchedHash=f.Sha256 }).ToList();
            if(mods.Count==0)return null;
            Dictionary<string,string> urls;
            try
            {
                urls=await (transport==null ? Modrinth.ResolveAsync(profile,mods,token) :
                    Modrinth.ResolveAsync(profile,mods,token,transport)).ConfigureAwait(false);
            }
            catch(Exception e) when(e is HttpRequestException || e is OperationCanceledException)
            {
                token.ThrowIfCancellationRequested();
                return "Couldn’t finish the Modrinth lookup. Kept the original sources for all "+
                    Format.Count(mods.Count,"mod")+". Edit the selection and review again to retry.";
            }
            // Commit only after every batch succeeds. Keep the original project
            // and file IDs so the same release still supports a launcher import.
            token.ThrowIfCancellationRequested();
            foreach(var file in manifest.Files)
            {
                if(!urls.TryGetValue(file.Path,out string url))continue;
                file.Source="modrinth";
                file.Url=url;
            }
            Policy.Validate(manifest);
            return null;
        }
    }
}
