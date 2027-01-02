using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace ModLink
{
    // Only the publisher's local state can grant permission for a particular binary.
    // A license in a downloaded profile is ordinary player data, never a receipt.
    internal sealed class BundleApproval
    {
        const string DirectoryName="approved-bundles", Prefix="config/modlink/licenses/";
        const int MaxNotice=65536;
        static readonly UTF8Encoding Utf8=new UTF8Encoding(false,true);
        static readonly StringComparer Paths=StringComparer.OrdinalIgnoreCase;
        readonly string jar,hash,receipt,receiptHash;
        string NoticePath=>Prefix+hash+".txt";

        BundleApproval(string path,string digest,string file)
        {
            jar=path;hash=digest;receipt=file;
            receiptHash=Files.Digest(Read());
        }

        internal static bool IsNotice(string path)=>path.StartsWith(Prefix,StringComparison.OrdinalIgnoreCase) &&
            Regex.IsMatch(path.Substring(Prefix.Length),@"\A[0-9a-fA-F]{64}\.[tT][xX][tT]\z");

        static string Folder(string state,Profile profile)
        {
            var dir=Path.GetFullPath(Path.Combine(PublishRules.Folder(state,profile),DirectoryName));
            Policy.RejectLinks(dir);
            if(Directory.Exists(dir) && dir.StartsWith(Path.GetFullPath(profile.Root).TrimEnd('\\','/')+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Keep publisher approvals outside the game folder.");
            return dir;
        }

        // A standalone approval folder doesn't require custom build or script rules.
        // Incomplete rule installations must still fail closed.
        internal static bool OnlyApprovals(string state,Profile profile)
        {
            string dir=Folder(state,profile);
            return Directory.Exists(dir) && Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(dir))
                .All(entry=>Paths.Equals(entry,dir));
        }

        byte[] Read()
        {
            Policy.RejectLinks(receipt);
            if(!File.Exists(receipt))throw new InvalidDataException("Missing local license approval for "+jar);
            using var input=File.OpenRead(receipt);
            if(input.Length<=0 || input.Length>MaxNotice)throw new InvalidDataException("Check the license size for "+jar);
            using var reader=new BinaryReader(input);
            var bytes=reader.ReadBytes((int)input.Length);
            string text;
            try { text=Utf8.GetString(bytes).TrimStart('\uFEFF'); }
            catch(DecoderFallbackException e) { throw new InvalidDataException("Expected a UTF-8 license for "+jar,e); }
            if(bytes.Length!=input.Length || string.IsNullOrWhiteSpace(text) ||
                text.Any(c=>char.IsControl(c) && c!='\r' && c!='\n' && c!='\t'))
                throw new InvalidDataException("Expected a plain text license for "+jar);
            return bytes;
        }

        internal static void Apply(string state,Profile profile,List<Selection> rows,Manifest previous)
        {
            // Don't import a previously installed companion as a publisher-supplied file.
            rows.RemoveAll(row=>IsNotice(row.Path));
            string dir=Folder(state,profile);
            if(!Directory.Exists(dir))return;
            var prior=previous?.Files.ToDictionary(f=>f.Path,Paths);
            long total=0;
            foreach(var row in rows.Where(r=>!r.Required && !r.CustomJar && r.CanBundle &&
                r.Path.StartsWith("mods/",StringComparison.OrdinalIgnoreCase)))
            {
                string path=Policy.Destination(profile.Root,row.Path);
                long size=new FileInfo(path).Length;
                if(size!=row.File.Size || size>Policy.MaxFile || (total+=size)>Policy.MaxTotal)
                    throw new InvalidDataException("Check file size and scan again. "+row.Path);
                string digest=Files.Hash(path);
                if(row.File.MatchedHash!=null && row.File.MatchedHash!=digest)
                    throw new IOException("Mod changed after source matching. Rescan "+row.Path);
                string file=Path.Combine(dir,digest+".txt");
                Policy.RejectLinks(file);
                if(!File.Exists(file))continue;
                row.Approval=new BundleApproval(row.Path,digest,file);
                row.File.MatchedHash=digest;
                if(!Policy.ValidUrl("modrinth",row.File.Url) && prior!=null && prior.TryGetValue(row.Path,out var old) &&
                    old.Sha256==digest && old.Source=="modrinth" && Policy.ValidUrl("modrinth",old.Url))
                    row.File.Url=old.Url;
                row.Bundle=true;
            }
        }

        byte[] Generate(Profile profile)
        {
            var notice=Read();
            if(Files.Digest(notice)!=receiptHash)
                throw new InvalidDataException("License approval changed. Rescan "+jar);
            var bytes=Utf8.GetBytes(Path.GetFileName(jar)+"\n\n"+Utf8.GetString(notice).TrimStart('\uFEFF'));
            var target=Policy.Destination(profile.Root,NoticePath);
            if(Directory.Exists(target) || (File.Exists(target) && (new FileInfo(target).Length!=bytes.Length || Files.Hash(target)!=Files.Digest(bytes))))
                throw new InvalidDataException("A local file conflicts with the generated license at "+NoticePath);
            return bytes;
        }

        internal void AddNotice(Profile profile,Manifest manifest,string path,string digest)
        {
            if(jar!=path || hash!=digest)throw new InvalidDataException("Check the exact mod approved for "+jar);
            var bytes=Generate(profile);
            manifest.Files.Add(new PackFile{Path=NoticePath,Source="asset",Url="",Size=bytes.Length,Sha256=Files.Digest(bytes)});
            manifest.BundleApprovals.Add(this);
        }

        internal static Dictionary<string,byte[]> Outputs(string state,Profile profile,Manifest manifest,CancellationToken token)
        {
            var result=new Dictionary<string,byte[]>(Paths);
            var files=manifest.Files.ToDictionary(f=>f.Path,Paths);
            foreach(var approval in manifest.BundleApprovals)
            {
                token.ThrowIfCancellationRequested();
                if(!Paths.Equals(approval.receipt,Path.Combine(Folder(state,profile),approval.hash+".txt")) ||
                    !files.TryGetValue(approval.jar,out var mod) || mod.Path!=approval.jar || mod.Source!="asset" || mod.Sha256!=approval.hash ||
                    !files.TryGetValue(approval.NoticePath,out var license) || license.Path!=approval.NoticePath || license.Source!="asset")
                    throw new InvalidDataException("The approved mod or license is missing. Rescan "+approval.jar);
                // An asset with this digest might already have been staged for another path.
                string path=Policy.Destination(profile.Root,approval.jar);
                if(new FileInfo(path).Length!=mod.Size || Files.Hash(path)!=approval.hash)
                    throw new IOException("The approved mod changed after review. Rescan "+approval.jar);
                var bytes=approval.Generate(profile);
                if(license.Size!=bytes.Length || license.Sha256!=Files.Digest(bytes))
                    throw new InvalidDataException("License changed after review. Rescan "+approval.jar);
                result.Add(approval.NoticePath,bytes);
            }
            if(files.Keys.Any(path=>IsNotice(path) && !result.ContainsKey(path)))
                throw new InvalidDataException("Scan the publisher profile again to verify the bundled mod licenses.");
            return result;
        }
    }
}
