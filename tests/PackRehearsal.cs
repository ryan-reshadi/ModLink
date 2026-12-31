using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace ModLink
{
    // Explicit developer command only. Never run the updater against the source.
    // The temporary signing key, exports and player profile belong to this run.
    internal static class PackRehearsal
    {
        static void Require(bool ok,string reason)
        {
            if(!ok)throw new InvalidOperationException(reason);
        }

        static Dictionary<string,string> ProtectedFiles(string path)
        {
            var result=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            void Add(string file)
            {
                Policy.RejectLinks(file);
                if(File.Exists(file))result.Add(file,Files.Hash(file));
            }
            foreach(string name in new[]{"options.txt","minecraftinstance.json","profile.json"})
                Add(Path.Combine(path,name));
            void Walk(string dir)
            {
                Policy.RejectLinks(dir);
                if(!Directory.Exists(dir))return;
                foreach(var file in Directory.EnumerateFiles(dir))Add(file);
                foreach(var child in Directory.EnumerateDirectories(dir))Walk(child);
            }
            Walk(Path.Combine(path,"config","craftedcore","cache"));
            return result;
        }

        internal static void Run(string bin,string run,string input,string[] sharedPaths)
        {
            var source=Profiles.Inspect(input)??throw new ArgumentException("Choose a recognized launcher profile with version metadata.");
            string root=source.Root.TrimEnd('\\')+"\\";
            Require(!root.StartsWith(bin,StringComparison.OrdinalIgnoreCase) && !bin.StartsWith(root,StringComparison.OrdinalIgnoreCase),
                "The rehearsal output and source profile must be separate.");
            Require(!source.Locked,"Use an editable source profile.");
            var before=ProtectedFiles(root);
            var state=Path.Combine(run,"state");
            var id=Regex.Replace(source.Name.ToLowerInvariant(),"[^a-z0-9]+","-").Trim('-');
            if(!Policy.ValidId(id))id="test-pack";
            Console.WriteLine("Inspecting editable "+source.Launcher+" profile offline...");
            var files=Profiles.Inventory(source);
            var rows=Publisher.Restore(files,null);
            foreach(string path in sharedPaths)
            {
                string filter=path.Replace('\\','/').TrimEnd('/');
                var selected=rows.Where(r=>!r.File.Suggested &&
                    (string.Equals(r.Path,filter,StringComparison.OrdinalIgnoreCase) ||
                    r.Path.StartsWith(filter+"/",StringComparison.OrdinalIgnoreCase))).ToList();
                Require(selected.Count!=0,"No eligible shared files for "+path);
                foreach(var row in selected)row.Include=true;
            }
            var active=rows.Where(r=>r.Include).ToList();
            Require(active.Count>0,"No selected files for the rehearsal.");
            // Isolate a busy authoring folder. A build may rewrite scripts while
            // the player test is running. Copy only eligible, selected content.
            var snapshot=new Profile{Root=Directory.CreateDirectory(Path.Combine(run,"source")).FullName,
                Minecraft=source.Minecraft,Loader=source.Loader,LoaderVersion=source.LoaderVersion,
                Launcher=source.Launcher,Name=source.Name};
            var captured=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            foreach(var row in active)
            {
                var dest=Policy.Destination(snapshot.Root,row.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                using(var content=File.OpenRead(Policy.Destination(root,row.Path)))
                using(var output=File.Open(dest,FileMode.CreateNew,FileAccess.Write))
                {
                    Require(content.Length==row.File.Size && content.Length<=Policy.MaxFile,"Source changed before capture. Run again.");
                    content.CopyTo(output);
                }
                captured[row.Path]=Files.Hash(dest);
            }
            foreach(var row in active)
                Require(Files.Hash(Policy.Destination(root,row.Path))==captured[row.Path],"Source changed during capture. Run again.");
            Console.WriteLine("Verified snapshot of "+active.Count+" selected files. Live edits are independent from here.");
            var deferred=active.FirstOrDefault(r=>r.Path.StartsWith("kubejs/",StringComparison.OrdinalIgnoreCase))
                ??active.LastOrDefault(r=>!r.File.Suggested)??active.Last();
            var first=active.Count>1?active.Where(r=>r!=deferred).ToList():active;
            var game=Directory.CreateDirectory(Path.Combine(run,"player")).FullName;
            var player=Profiles.Custom(game);
            player.Minecraft=source.Minecraft;player.Loader=source.Loader;player.LoaderVersion=source.LoaderVersion;
            string[] personal={"options.txt","config/craftedcore/cache/player.json","saves/Example/level.dat","mods/local-extra.jar"};
            foreach(var path in personal)
            {
                string local=Path.Combine(game,path);
                Directory.CreateDirectory(Path.GetDirectoryName(local));
                File.WriteAllText(local,"local sentinel");
            }
            var token=CancellationToken.None;
            (Manifest pack,SyncPlan plan,int transfers,long bytes) Exercise(int version,List<Selection> choices)
            {
                Console.WriteLine("Signing local release "+version+" with "+choices.Count+" files...");
                var m=Publisher.Prepare(snapshot,id,"Local rehearsal","ModLink",version,"",choices,token);
                var folder=Publisher.Export(state,snapshot,m,Path.Combine(run,"exports"),token);
                var signed=Signing.Open(Path.Combine(folder,"pack.json"));
                var plan=Sync.Preview(state,player,signed);
                Require(plan.Conflicts==0,"Unexpected local conflict.");
                Require(plan.Downloads.Count==(version==1?first.Count:active.Count-first.Count),"Unexpected download plan.");
                int transfers=0;long bytes=0;
                Console.WriteLine("Applying "+Format.Count(plan.Downloads.Count,"file")+" to disposable player...");
                Sync.Apply(state,player,signed,plan,(f,d)=>{
                    if(f.Source=="asset") {transfers++;bytes+=f.Size;PlayerFiles.Local(folder,f,d);}
                    else PlayerFiles.Supply(Policy.Destination(snapshot.Root,f.Path),f,d);
                },null);
                Require(Sync.Preview(state,player,signed).Changes==0,"Repeat update would change files.");
                foreach(var path in personal)
                    Require(File.ReadAllText(Path.Combine(game,path))=="local sentinel","A player file changed.");
                Require(!Directory.EnumerateDirectories(game,".modlink-*").Any(),"Staging data remained.");
                return (signed.Manifest,plan,transfers,bytes);
            }
            var v1=Exercise(1,first);
            var v2=Exercise(2,active);
            foreach(var f in v2.pack.Files)
            {
                Require(captured[f.Path]==f.Sha256,"Staged source changed during the rehearsal.");
                Require(Files.Hash(Policy.Destination(game,f.Path))==f.Sha256,"Player file mismatch.");
            }
            var after=ProtectedFiles(root);
            Require(before.Count==after.Count && before.All(p=>after.TryGetValue(p.Key,out var h)&&p.Value==h),
                "Launcher metadata, options or cache changed during the run.");
            var groups=AssetBlocks.Physical(v2.pack);
            var refs=CurseForgeImport.Count(v2.pack);
            var reportPath=Path.Combine(bin,"rehearsal",id+"-"+Files.Key(root.ToUpperInvariant()).Substring(0,8));
            Policy.RejectLinks(reportPath);
            Directory.CreateDirectory(reportPath);
            if(refs>0)
            {
                var import=CurseForgeImport.Create(v2.pack);
                using var archive=new ZipArchive(new MemoryStream(import),ZipArchiveMode.Read);
                Require(archive.Entries.Count==2 && archive.GetEntry("overrides/").Length==0,"Unexpected ZIP content.");
                using var reader=new StreamReader(archive.GetEntry("manifest.json").Open());
                var parsed=new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(reader.ReadToEnd());
                var pairs=((System.Collections.IEnumerable)parsed["files"]).Cast<Dictionary<string,object>>()
                    .Select(r=>r["projectID"]+"/"+r["fileID"]).OrderBy(r=>r);
                Require(pairs.SequenceEqual(v2.pack.Files.Where(f=>f.CurseForge!=null)
                    .Select(f=>f.CurseForge.Project+"/"+f.CurseForge.File).OrderBy(r=>r)),"Import references changed.");
                var zip=Path.Combine(reportPath,"first-install.zip");
                Policy.RejectLinks(zip);
                Files.AtomicWrite(zip,import);
            }
            var summary=new List<string>{
                "# Offline rehearsal passed","",
                source.Launcher+" · Minecraft "+source.Minecraft+" · "+source.Loader+" "+source.LoaderVersion,"",
                "The game folder was a read-only source. ModLink used a temporary publisher key and a disposable player profile. No launcher, website or network service was used.","",
                "## Selection","",
                "| Area | Selected | Eligible |","| --- | ---: | ---: |"
            };
            foreach(var section in rows.GroupBy(r=>r.Path.Split('/')[0]))
                summary.Add("| "+section.Key+" | "+section.Count(r=>r.Include)+" | "+section.Count()+" |");
            summary.AddRange(new[]{
                "",
                "- "+refs+" exact CurseForge references checked against the generated ZIP. Only use it for a new profile.",
                "- "+v2.pack.Files.Count(f=>f.Source=="manual" && f.CurseForge==null)+" manual files without a CurseForge import reference.",
                "- "+v2.pack.Files.Where(f=>f.Source=="asset").Select(f=>f.Sha256).Distinct().Count()+" unique bundled files became "+groups.Count+" assets ("+Format.Bytes(groups.Sum(f=>f.Size))+") plus the signed manifest.",
                "",
                "## Results","",
                "- The initial install wrote "+v1.plan.Downloads.Count+" files. External mod downloads were simulated with matching local originals.",
                "- The second release added "+Format.Count(v2.plan.Downloads.Count,"file")+" and fetched "+Format.Count(v2.transfers,"shared asset")+" ("+Format.Bytes(v2.bytes)+"). Repeating it required zero changes.",
                "- All "+v2.pack.Files.Count+" final files matched the verified source snapshot by SHA-256. The player's synthetic keybinds, cache, world and extra mod were untouched.",
                "- "+after.Count+" original launcher, options and cache files were unchanged by SHA-256.",
                "",
                "This run does not test a real launcher import, gameplay, distribution permissions or live publishing. The temporary release numbers and keys have no effect on your real publishing history."
            });
            var report=Path.Combine(reportPath,"REPORT.md");
            Policy.RejectLinks(report);
            Files.AtomicWrite(report,Encoding.UTF8.GetBytes(string.Join(Environment.NewLine,summary)+Environment.NewLine));
            Console.WriteLine("Offline rehearsal passed. Local results in "+report);
        }
    }
}
