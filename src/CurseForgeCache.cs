using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace ModLink
{
    // Local, player-owned downloads only. No launcher credentials, URLs or pack
    // metadata. A signed reference and the hash of the bytes are both required.
    internal static class CurseForgeCache
    {
        static string Location(string state,PackFile file) =>
            Path.Combine(state,"curseforge-files",file.Sha256+".jar");

        static bool Available(string path,PackFile file)
        {
            Policy.RejectLinks(path);
            return File.Exists(path) && new FileInfo(path).Length==file.Size && Files.Hash(path)==file.Sha256;
        }

        static bool Unavailable(Exception e) => e is IOException || e is InvalidDataException ||
            e is UnauthorizedAccessException || e is System.Security.SecurityException;

        internal static Dictionary<string,string> Find(string state,Manifest m,IEnumerable<PackFile> missing,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Policy.Validate(m);
            var result=new Dictionary<string,string>();
            foreach(var file in CurseForgeImport.Missing(m,missing))
            {
                token.ThrowIfCancellationRequested();
                string path=Location(state,file);
                try { if(Available(path,file))result[file.Sha256]=path; }
                catch(Exception e) when(Unavailable(e)) { } // The launcher can still supply the file.
            }
            return result;
        }

        // Publish a fully written and verified copy before permitting cleanup.
        // If the cache is unavailable, the original remains usable for this install.
        internal static bool Store(string state,List<PackFile> requested,Dictionary<string,string> found,CancellationToken token)
        {
            try
            {
                foreach(var file in requested)
                {
                    token.ThrowIfCancellationRequested();
                    string path=Location(state,file);
                    if(!Available(path,file))
                    {
                        string source=found[file.Sha256];
                        Policy.RejectLinks(source);
                        Directory.CreateDirectory(Path.GetDirectoryName(path));
                        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
                        bool created=false;
                        try
                        {
                            using(var input=File.OpenRead(source))
                            {
                                if(input.Length!=file.Size)return false;
                                using var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None);
                                created=true;
                                input.CopyTo(output);
                                output.Flush(true);
                            }
                            token.ThrowIfCancellationRequested();
                            if(!Available(temp,file))return false;
                            Policy.RejectLinks(path);
                            if(File.Exists(path))File.Replace(temp,path,null);
                            else File.Move(temp,path);
                            created=false;
                            if(!Available(path,file))return false;
                        }
                        finally { if(created)File.Delete(temp); }
                    }
                    found[file.Sha256]=path;
                }
                return true;
            }
            catch(Exception e) when(Unavailable(e)) { return false; }
        }
    }
}
