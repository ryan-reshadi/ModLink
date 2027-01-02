using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Web.Script.Serialization;

namespace ModLink
{
    internal static class CurseForgeHandoffTests
    {
        public static void Run(string root)
        {
            int checks=0;
            void Check(bool ok,string label)
            {
                if(!ok)throw new Exception("CurseForge handoff test failed: "+label);
                checks++;
            }
            string state=Path.Combine(root,"state"),instances=Path.Combine(root,"minecraft","Instances");
            string CreateProfile(string name)
            {
                string folder=Path.Combine(instances,name);
                Directory.CreateDirectory(Path.Combine(folder,"mods"));
                File.WriteAllText(Path.Combine(folder,"minecraftinstance.json"),new JavaScriptSerializer().Serialize(new {
                    name,gameVersion="1.20.1",isUnlocked=true,baseModLoader=new {name="forge-47.4.0"}
                }));
                return folder;
            }
            var target=Profiles.Inspect(CreateProfile("Player"));
            var sibling=CreateProfile("Other");
            string cached=Path.Combine(sibling,"mods","renamed.jar");
            File.WriteAllText(cached,"cached");
            File.WriteAllText(Path.Combine(sibling,"mods","needed.jar"),"WRONG!");
            File.WriteAllText(Path.Combine(target.Root,"mods","present.jar"),"present");
            File.WriteAllText(Path.Combine(target.Root,"options.txt"),"personal");
            string[] Snapshot(string folder)=>Directory.GetFileSystemEntries(folder,"*",SearchOption.AllDirectories)
                .OrderBy(path=>path).Select(path=>Directory.Exists(path)?path:path+" "+Files.Hash(path)).ToArray();
            var before=Snapshot(target.Root);
            var otherBefore=Snapshot(sibling);

            PackFile Mod(string name,int project)=>new PackFile{
                Path="mods/"+name+".jar",Source="manual",Size=name.Length,Sha256=Files.Key(name),
                CurseForge=new CurseReference{Project=project,File=project+100},
                Url="https://www.curseforge.com/minecraft/mc-mods/"+name+"/files/"+(project+100)
            };
            var direct=Mod("automatic",4);
            direct.Source="modrinth";
            direct.Url="https://cdn.modrinth.com/data/test/versions/demo/automatic.jar";
            var draft=new Manifest{
                PackId="test-pack",Name="Test pack",Publisher="Tests",Version=1,
                Minecraft=target.Minecraft,Loader=target.Loader,LoaderVersion=target.LoaderVersion,
                Files={Mod("cached",1),Mod("needed",2),Mod("present",3),direct,
                    new PackFile{Path="mods/manual.jar",Sha256=Files.Key("manual"),Size=6,Source="manual"}}
            };
            var release=Signing.Verify(Signing.Sign(state,draft));
            var missing=Sync.Preview(state,target,release).Downloads;
            // The plan cannot override the signed IDs, even when it includes a stale reference.
            missing.Single(f=>f.Path=="mods/needed.jar").CurseForge=new CurseReference{Project=999,File=999};
            Dictionary<string,string> Fetch(Action<string,CancellationToken> submit,CancellationToken token=default,string testState=null)=>
                CurseForgeHandoff.FetchAsync(testState??state,target,release.Manifest,missing,_=>{},token,submit,0).GetAwaiter().GetResult();

            int calls=0;
            void Unexpected(string path,CancellationToken token)=>throw new Exception("Unexpected launcher submission.");
            try { Fetch(Unexpected,new CancellationToken(true)); throw new Exception("Pre-cancelled handoff proceeded."); }
            catch(OperationCanceledException) { }
            var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string lastZip=null;
            string InspectZip(string path)
            {
                calls++;
                lastZip=path;
                var name=Path.GetFileNameWithoutExtension(path);
                Check(Path.GetExtension(path)==".zip" && name.StartsWith("ModLink-",StringComparison.Ordinal) &&
                    name.Length>"ModLink-".Length && names.Add(name),"separate temporary ZIP for each import");
                using var zip=ZipFile.OpenRead(path);
                Check(zip.Entries.Count==2 && zip.GetEntry("overrides/").Length==0,"only manifest and empty overrides");
                using var reader=new StreamReader(zip.GetEntry("manifest.json").Open());
                var json=reader.ReadToEnd();
                dynamic spec=new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(json);
                Check(spec["name"]==name && ((System.Collections.ICollection)spec["files"]).Count==1 &&
                    spec["files"][0]["projectID"]==2 && spec["files"][0]["fileID"]==102 &&
                    spec["files"][0]["required"]==true && !json.Contains("http") && !json.Contains(".jar"),
                    "request only the remaining signed launcher reference");
                return name;
            }
            var partial=Fetch((path,token)=>InspectZip(path));
            Check(calls==1 && partial.Count==1 && partial[Files.Key("cached")]==cached,
                "timeout keeps the exact sibling match and ignores a same-size impostor");
            Check(!File.Exists(lastZip),"remove the reference ZIP after timeout");
            using(var cancel=new CancellationTokenSource())
            {
                try
                {
                    Fetch((path,token)=>{ InspectZip(path); cancel.Cancel(); },cancel.Token);
                    throw new Exception("Cancellation after submission was ignored.");
                }
                catch(OperationCanceledException) { }
                Check(calls==2 && !File.Exists(lastZip),"stop pickup and remove the reference ZIP on cancellation");
            }
            var needed=release.Manifest.Files.Single(f=>f.Path=="mods/needed.jar");
            string Import(string zip)
            {
                string name=InspectZip(zip);
                string helper=CurseForgeTemporaryTests.CreateImportedProfile(instances,zip,release.Manifest.Files);
                Check(helper==Path.Combine(instances,name),"launcher creates the reserved profile");
                File.WriteAllText(Path.Combine(helper,needed.Path),"needed");
                return helper;
            }
            string imported=null;
            string copy=Path.Combine(state,"curseforge-files",needed.Sha256+".jar");
            var complete=Fetch((path,token)=>imported=Import(path));
            Check(calls==3 && complete.Count==2 && complete[Files.Key("cached")]==cached &&
                complete[needed.Sha256]==copy && Files.Hash(copy)==needed.Sha256,
                "one submission merges the sibling match with a verified cached download");
            Check(!File.Exists(lastZip) && !Directory.Exists(imported),"remove the ZIP and verified temporary profile");
            var reused=Fetch(Unexpected);
            Check(reused.Count==2 && reused[needed.Sha256]==copy,"reuse the cache without a launcher submission");
            File.WriteAllText(copy,"WRONG!");
            Check(!CurseForgeCache.Find(state,release.Manifest,missing,CancellationToken.None).ContainsKey(needed.Sha256),
                "reject a same-size corrupt cache entry");

            string[] editedBefore=null;
            var edited=Fetch((path,token)=>{
                imported=Import(path);
                File.WriteAllText(Path.Combine(imported,"options.txt"),"keep my settings");
                editedBefore=Snapshot(imported);
            },testState:Path.Combine(root,"other-state"));
            Check(calls==4 && Files.Hash(edited[needed.Sha256])==needed.Sha256 && !File.Exists(lastZip) &&
                editedBefore.SequenceEqual(Snapshot(imported)),"keep an altered helper intact while supplying its exact JAR");
            Check(before.SequenceEqual(Snapshot(target.Root)) && otherBefore.SequenceEqual(Snapshot(sibling)),
                "leave the active profile and existing sibling untouched");
            Console.WriteLine("CurseForge handoff checks passed: "+checks);
        }
    }
}
