using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace ModLink
{
    // Opt-in publisher settings, outside the game, the release and the player link.
    // A downloaded pack cannot supply rules, pick an external path or run a build command.
    public sealed class PublishRules
    {
        public string PackId { get; set; }
        public string HelperPath { get; set; }
        public string HelperHash { get; set; }
        public string DependencyPath { get; set; }
        public string DependencyHash { get; set; }
        public string ExcludeFolder { get; set; }
        public string ScriptPath { get; set; }
        public List<PrivateBlock> PrivateBlocks { get; set; }
        public List<string> RejectText { get; set; }
        public bool AutoIncludeKubeJsScripts { get; set; }
        public string CustomBuildRoot { get; set; }
        public List<string> ApprovedJarHashes { get; set; }
        public List<int> OwnedCurseForgeProjects { get; set; }

        public sealed class PrivateBlock
        {
            public int Lines { get; set; }
            public string FirstLineHash { get; set; }
            public string Hash { get; set; }
        }

        static readonly UTF8Encoding Utf8=new UTF8Encoding(false,true);
        static readonly StringComparer Paths=StringComparer.OrdinalIgnoreCase;
        readonly Dictionary<string,byte[]> outputs=new Dictionary<string,byte[]>(Paths);

        internal static string Folder(string state,Profile profile) =>
            Path.Combine(state,"publish-rules",Path.GetFileNameWithoutExtension(Publisher.Record(state,profile)));

        static void Require(bool condition,string reason)
        {
            if(!condition)throw new InvalidDataException("Publishing stopped. "+reason);
        }

        static byte[] Read(string path,int limit)
        {
            Policy.RejectLinks(path);
            using var input=File.OpenRead(path);
            Require(input.Length>0 && input.Length<=limit,"Check the size of "+Path.GetFileName(path)+".");
            using var reader=new BinaryReader(input);
            return reader.ReadBytes((int)input.Length);
        }

        internal static PublishRules Load(string state,Profile profile,string packId,bool required)
        {
            string folder=Folder(state,profile);
            Policy.RejectLinks(folder);
            if(!Directory.Exists(folder))
            {
                Require(!required,"Restore the missing publisher rules for this profile.");
                return null;
            }
            var r=Json.Decode<PublishRules>(Read(Path.Combine(folder,"rules.json"),65536));
            Require(r!=null && Policy.ValidId(r.PackId) && r.PackId==packId,"The local rules belong to another pack.");
            Require((r.CustomBuildRoot==null || (Regex.IsMatch(r.CustomBuildRoot,@"\A[a-zA-Z0-9_-]{1,80}\z") &&
                !Policy.Roots.Contains(r.CustomBuildRoot,Paths))) &&
                r.ApprovedJarHashes?.Any(h=>!Regex.IsMatch(h??"",@"\A[0-9a-f]{64}\z"))!=true &&
                r.OwnedCurseForgeProjects?.Any(id=>id<=0)!=true,"Check this profile's custom mod settings.");
            Policy.CheckPath(r.HelperPath);
            Policy.CheckPath(r.DependencyPath);
            Policy.CheckPath(r.ScriptPath);
            Require(r.HelperPath.StartsWith("mods/") && r.DependencyPath.StartsWith("mods/") &&
                !Paths.Equals(r.HelperPath,r.DependencyPath) && r.ScriptPath.EndsWith(".js") &&
                r.PrivateBlocks?.Count>0 && r.PrivateBlocks.Count<=32 &&
                r.RejectText?.Count>0 && !r.RejectText.Any(string.IsNullOrWhiteSpace) &&
                !string.IsNullOrEmpty(r.ExcludeFolder) && r.ExcludeFolder.EndsWith("/") &&
                Policy.Allowed(r.ExcludeFolder+"check.json"),"Check this profile's local publishing rules.");
            byte[] helper=Read(Path.Combine(folder,"helper.jar"),8*1024*1024);
            Require(Files.Digest(helper)==r.HelperHash,"The release helper changed. Restore the approved copy.");
            string jar=Policy.Destination(profile.Root,r.DependencyPath);
            Require(File.Exists(jar) && Files.Hash(jar)==r.DependencyHash,
                "Check helper compatibility with "+r.DependencyPath+" before releasing.");
            r.outputs.Add(r.HelperPath,helper);
            r.outputs.Add(r.ScriptPath,r.PublicScript(Read(Policy.Destination(profile.Root,r.ScriptPath),1024*1024)));
            return r;
        }

        // Locate reviewed whole-line blocks independent of their offsets. Edits around
        // them are preserved. Ambiguous, missing or changed blocks need local review.
        byte[] PublicScript(byte[] original)
        {
            string text=Utf8.GetString(original).TrimStart('\uFEFF').Replace("\r\n","\n");
            string[] lines=text.Split('\n');
            var removed=new bool[lines.Length];
            var hashes=lines.Select(Files.Key).ToArray();
            foreach(var block in PrivateBlocks)
            {
                Require(block!=null && block.Lines>0 && block.Lines<lines.Length,"Check the private block definition.");
                int start=Array.IndexOf(hashes,block.FirstLineHash);
                Require(start>=0 && start==Array.LastIndexOf(hashes,block.FirstLineHash) &&
                    start<=lines.Length-block.Lines &&
                    Files.Key(string.Join("\n",lines,start,block.Lines)+"\n")==block.Hash,
                    "A private block changed or moved into multiple places in "+ScriptPath+". Review it before publishing.");
                for(int n=start;n<start+block.Lines;n++)
                {
                    Require(!removed[n],"Overlapping private blocks in "+ScriptPath+".");
                    removed[n]=true;
                }
            }
            string result=string.Join("\n",lines.Where((line,n)=>!removed[n]));
            Require(!string.IsNullOrWhiteSpace(result) && !ContainsPrivateText(result),
                "Private content remains in "+ScriptPath+". Check the release filter.");
            return Utf8.GetBytes(result);
        }

        bool ContainsPrivateText(string text)=>RejectText.Any(s=>text.IndexOf(s,StringComparison.OrdinalIgnoreCase)>=0);
        bool Excluded(string path)=>path.StartsWith(ExcludeFolder,StringComparison.OrdinalIgnoreCase);

        // Only look at the publisher's own build outputs. Never ship a build directory
        // or substitute a newer build for the JAR actually installed in the game.
        IEnumerable<string> BuildFolders(Profile profile)
        {
            if(CustomBuildRoot==null)yield break;
            string root=Path.Combine(profile.Root,CustomBuildRoot);
            Policy.RejectLinks(root);
            if(!Directory.Exists(root))yield break;
            foreach(string project in Directory.EnumerateDirectories(root))
            {
                if(Path.GetFileName(project).StartsWith(".",StringComparison.Ordinal))continue;
                string libs=Path.Combine(project,"build","libs");
                Policy.RejectLinks(libs);
                if(Directory.Exists(libs))yield return libs;
            }
        }

        void MatchCustomJars(Profile profile,Publication prior,List<Selection> rows)
        {
            if(CustomBuildRoot==null && ApprovedJarHashes==null && OwnedCurseForgeProjects==null)return;
            var approved=new HashSet<string>(ApprovedJarHashes??new List<string>(),StringComparer.OrdinalIgnoreCase);
            var previous=new HashSet<string>(prior.CustomBuildHashes??new List<string>());
            var folders=BuildFolders(profile).ToList();
            foreach(var row in rows.Where(r=>!r.Required && r.Path.StartsWith("mods/",StringComparison.OrdinalIgnoreCase)))
            {
                var file=row.File;
                bool owned=file.CurseForge!=null && file.MatchedHash!=null &&
                    OwnedCurseForgeProjects?.Contains(file.CurseForge.Project)==true;
                string digest=file.MatchedHash??Files.Hash(Policy.Destination(profile.Root,row.Path));
                if(!owned && !approved.Contains(digest))
                {
                    // A missing launcher match alone does not establish ownership.
                    if(CustomBuildRoot==null || file.CurseForge!=null || !string.IsNullOrEmpty(file.Url))continue;
                    if(!previous.Contains(digest) && !folders.Any(dir=>{
                        string output=Path.Combine(dir,Path.GetFileName(row.Path));
                        Policy.RejectLinks(output);
                        return File.Exists(output) && new FileInfo(output).Length==file.Size && Files.Hash(output)==digest;
                    }))continue;
                    row.LocalBuild=true;
                }
                file.MatchedHash=digest; // Prepare rechecks the installed bytes before review.
                row.CustomJar=true;
            }
        }

        internal void Apply(Profile profile,Publication prior,List<Selection> rows)
        {
            rows.RemoveAll(row=>Excluded(row.Path));
            Require(!rows.Any(row=>Paths.Equals(row.Path,HelperPath)),"The release-only helper is already in the game folder.");
            Require(rows.Any(row=>Paths.Equals(row.Path,ScriptPath)) && rows.Any(row=>Paths.Equals(row.Path,DependencyPath)),
                "Check the required script and helper dependency.");
            rows.Insert(0,new Selection{File=new Candidate{Path=HelperPath,Size=outputs[HelperPath].Length}});
            // Use the same history as "Show only new files" so a deliberately
            // omitted script stays out on subsequent releases.
            var added=AutoIncludeKubeJsScripts ? Publisher.NewFiles(prior,rows) : null;
            foreach(var row in rows)
            {
                if(outputs.TryGetValue(row.Path,out byte[] bytes))row.SetReleaseCopy(bytes);
                // Policy.CheckPath admits JavaScript only in KubeJS's three script trees.
                else if(added!=null && added.Contains(row.Path) && row.Path.EndsWith(".js",StringComparison.OrdinalIgnoreCase))
                {
                    row.NewScript=true;
                    row.Include=true;
                }
                if(Paths.Equals(row.Path,DependencyPath))
                {
                    row.File.MatchedHash=DependencyHash;
                    row.Required=true;
                }
            }
            MatchCustomJars(profile,prior,rows);
        }

        internal void Validate(Profile profile,Manifest m,CancellationToken token)
        {
            Require(!m.Files.Any(f=>Excluded(f.Path)) &&
                m.Files.Any(f=>Paths.Equals(f.Path,DependencyPath) && f.Sha256==DependencyHash),
                "Check excluded folders and the required helper dependency.");
            foreach(var item in outputs)
                Require(m.Files.Any(f=>Paths.Equals(f.Path,item.Key) && f.Source=="asset" &&
                    f.Size==item.Value.Length && f.Sha256==Files.Digest(item.Value)),
                    "The release copy of "+item.Key+" is missing or changed. Scan the profile again.");
            // Also catch a duplicate of a private registration in another selected script.
            foreach(var f in m.Files.Where(f=>f.Path.EndsWith(".js",StringComparison.OrdinalIgnoreCase) && !Paths.Equals(f.Path,ScriptPath)))
            {
                token.ThrowIfCancellationRequested();
                string path=Policy.Destination(profile.Root,f.Path);
                Require(!File.ReadLines(path,Utf8).Any(ContainsPrivateText),
                    "Private content found in "+f.Path+". Deselect the file or remove the private content and scan again.");
            }
        }

        internal byte[] Output(string path)=>outputs.TryGetValue(path,out byte[] bytes)?bytes:null;
    }
}
