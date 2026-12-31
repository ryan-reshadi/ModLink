using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace ModLink
{
    public static class PlayerFiles
    {
        public static void Local(string folder,PackFile file,string destination)
        {
            if (file.Source!="asset" || !System.Text.RegularExpressions.Regex.IsMatch(file.Sha256??"", @"\A[0-9a-f]{64}\z"))
                throw new InvalidDataException("Invalid bundled asset.");
            Supply(Path.Combine(folder,file.AssetName),file,destination);
        }

        public static void Supply(string path, PackFile file,string destination)
        {
            Policy.RejectLinks(path);
            if (!File.Exists(path) || new FileInfo(path).Length!=file.Size)
                throw new InvalidDataException("Missing or incomplete file for "+file.Path+". Keep the entire release folder together.");
            // Sync verifies the staged file hash again before committing.
            using (var input=File.OpenRead(path))
            using (var output=File.Open(destination,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                input.CopyTo(output);
        }

        public static Dictionary<string,string> Match(IEnumerable<string> paths, IEnumerable<PackFile> needed,CancellationToken token)
        {
            var remaining=needed.ToLookup(f=>f.Size);
            var result=new Dictionary<string,string>();
            foreach(var path in paths)
            {
                token.ThrowIfCancellationRequested();
                Policy.RejectLinks(path);
                var sameSize=remaining[new FileInfo(path).Length];
                if(!sameSize.Any()) continue;
                var hash=Files.Hash(path);
                if(sameSize.Any(f=>f.Sha256==hash))result[hash]=path;
            }
            return result;
        }
    }
}
