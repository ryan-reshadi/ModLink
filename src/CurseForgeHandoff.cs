using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ModLink
{
    internal static class CurseForgeHandoff
    {
        internal static bool Supported(Profile p) => p.Launcher=="CurseForge" && !p.Locked &&
            string.Equals(Directory.GetParent(p.Root)?.Name,"Instances",StringComparison.OrdinalIgnoreCase);

        // The launcher sees a new profile with IDs only. The original profile is
        // never a download destination. The user still reviews and applies in Sync.
        internal static async Task<Dictionary<string,string>> FetchAsync(string state,Profile target,Manifest m,
            IEnumerable<PackFile> missing,Action<string> status,CancellationToken token,
            Action<string,CancellationToken> submit,int waitSeconds=300,Action<string> retained=null)
        {
            token.ThrowIfCancellationRequested();
            Policy.Validate(m);
            if(!Supported(target) || CurseForgeImport.Count(m)==0)
                throw new InvalidOperationException("Select an editable profile under CurseForge’s Instances folder.");
            var requested=CurseForgeImport.Missing(m,missing).ToList();
            var found=await Task.Run(()=>{
                var hits=CurseForgeCache.Find(state,m,requested,token);
                var rest=requested.Where(f=>!hits.ContainsKey(f.Sha256));
                foreach(var hit in CurseForgeRecovery.Find(target,m,rest,token))hits[hit.Key]=hit.Value;
                return hits;
            },token).ConfigureAwait(false);
            var needed=requested.Where(f=>!found.ContainsKey(f.Sha256)).ToList();
            if(needed.Count==0)return found;
            var receipt=CurseForgeTemporary.Reserve(target,m,needed);
            var requestedFromLauncher=needed.ToList();
            string name=receipt.Name;
            string folder=Path.Combine(state,"imports");
            string zip=Path.Combine(folder,name+".zip");
            Policy.RejectLinks(zip);
            Directory.CreateDirectory(folder);
            byte[] data=CurseForgeImport.Build(m,needed,name);
            token.ThrowIfCancellationRequested();
            // Keep a read-only share on the exact ZIP until the launcher finishes.
            // Cleanup requires a separate, single-use receipt for this submission.
            bool created=false;
            try
            {
                using(var output=new FileStream(zip,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    created=true;
                    output.Write(data,0,data.Length);
                }
                using var guard=File.OpenRead(zip);
                if(Files.Hash(zip)!=Files.Digest(data))throw new IOException("The import file changed. Try again.");
                status?.Invoke("Asking CurseForge to install "+Format.Count(needed.Count,"mod")+" in "+name+"…");
                await Task.Run(()=>submit(zip,token),token).ConfigureAwait(false);
                var clock=Stopwatch.StartNew();
                do
                {
                    token.ThrowIfCancellationRequested();
                    foreach(var hit in CurseForgeRecovery.Find(target,m,needed,token,name))found[hit.Key]=hit.Value;
                    needed.RemoveAll(f=>found.ContainsKey(f.Sha256));
                    if(needed.Count==0 || clock.Elapsed.TotalSeconds>=waitSeconds)break;
                    status?.Invoke("CurseForge is downloading in the background. "+found.Count+" of "+requested.Count+
                        " matched. Check CurseForge for prompts if progress stops.");
                    await Task.Delay(1500,token).ConfigureAwait(false);
                }while(true);
                if(needed.Count==0)
                {
                    status?.Invoke("Verifying downloaded mods and cleaning up the temporary profile…");
                    if(CurseForgeCache.Store(state,requestedFromLauncher,found,token))
                    {
                        // Give the launcher time to flush its profile metadata and close file handles.
                        if(waitSeconds>0)await Task.Delay(1200,token).ConfigureAwait(false);
                        token.ThrowIfCancellationRequested();
                        if(!receipt.TryRemove(found))retained?.Invoke(name);
                    }
                    else retained?.Invoke(name);
                }
                return found;
            }
            finally
            {
                if(created)
                {
                    try
                    {
                        Policy.RejectLinks(zip);
                        if(File.Exists(zip) && Files.Hash(zip)==Files.Digest(data))File.Delete(zip);
                    }
                    catch(Exception e) when(e is IOException || e is InvalidDataException || e is UnauthorizedAccessException)
                    { /* The launcher may still have the reference ZIP open after cancellation. */ }
                }
            }
        }
    }
}
