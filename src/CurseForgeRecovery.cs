using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace ModLink
{
    // Opt-in only. Never search outside the selected launcher's instance tree
    // and its own Minecraft downloads folder. Sync rechecks each staged copy.
    internal static class CurseForgeRecovery
    {
        static bool Unreadable(Exception e) => e is IOException || e is InvalidDataException ||
            e is UnauthorizedAccessException || e is System.Security.SecurityException || e is ArgumentException;

        static bool HasMarker(string folder)
        {
            Policy.RejectLinks(folder);
            string marker=Path.Combine(folder,"minecraftinstance.json");
            Policy.RejectLinks(marker);
            return File.Exists(marker);
        }

        internal static Dictionary<string,string> Find(Profile target,Manifest manifest,IEnumerable<PackFile> missing,
            CancellationToken token,string profileName=null)
        {
            token.ThrowIfCancellationRequested();
            var found=new Dictionary<string,string>();
            if(target?.Launcher!="CurseForge" || !Regex.IsMatch(target.Root??"", @"\A[a-zA-Z]:[\\/]") ||
                (profileName!=null && string.IsNullOrWhiteSpace(profileName)))return found;
            // Missing rows come from a plan. Take sizes and hashes from the verified release.
            var needed=CurseForgeImport.Missing(manifest,missing).GroupBy(f=>f.Size)
                .ToDictionary(g=>g.Key,g=>new HashSet<string>(g.Select(f=>f.Sha256)));
            if(needed.Count==0)return found;
            var scope=profileName==null ? null : new Regex(@"\A"+Regex.Escape(profileName)+@"( \([0-9]+\))?\z",
                RegexOptions.CultureInvariant|RegexOptions.IgnoreCase);

            void Search(string folder)
            {
                Policy.RejectLinks(folder);
                var dir=new DirectoryInfo(folder);
                if(!dir.Exists)return;
                foreach(var file in dir.EnumerateFiles("*.jar",SearchOption.TopDirectoryOnly))
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        // Framework wildcards may also match longer extensions or short names.
                        if(!file.Extension.Equals(".jar",StringComparison.OrdinalIgnoreCase) ||
                            (file.Attributes & FileAttributes.ReparsePoint)!=0)continue;
                        long size=file.Length;
                        if(!needed.TryGetValue(size,out var hashes))continue;
                        Policy.RejectLinks(file.FullName);
                        string hash=Files.Hash(file.FullName);
                        token.ThrowIfCancellationRequested();
                        if(!hashes.Remove(hash))continue;
                        found[hash]=file.FullName;
                        if(hashes.Count==0)needed.Remove(size);
                        if(needed.Count==0)return;
                    }
                    catch(Exception e) when(Unreadable(e)) { } // Still downloading, locked or linked.
                }
            }

            try
            {
                var selected=new DirectoryInfo(target.Root);
                var instances=selected.Parent;
                string root=selected.FullName.TrimEnd('\\','/');
                if(instances==null || !instances.Name.Equals("Instances",StringComparison.OrdinalIgnoreCase) ||
                    !HasMarker(root))return found;
                foreach(var sibling in instances.EnumerateDirectories())
                {
                    token.ThrowIfCancellationRequested();
                    if(sibling.FullName.Equals(root,StringComparison.OrdinalIgnoreCase) ||
                        (scope!=null && !scope.IsMatch(sibling.Name)))continue;
                    try
                    {
                        if(HasMarker(sibling.FullName))Search(Path.Combine(sibling.FullName,"mods"));
                    }
                    catch(Exception e) when(Unreadable(e)) { } // Skip unavailable profiles independently.
                    if(needed.Count==0)return found;
                }
                var game=instances.Parent;
                if(scope==null && game!=null && game.Name.Equals("minecraft",StringComparison.OrdinalIgnoreCase))
                    Search(Path.Combine(game.FullName,"Downloads"));
            }
            catch(Exception e) when(Unreadable(e)) { } // The launcher may move folders during an import.
            return found;
        }
    }
}
