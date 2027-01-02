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
            string[] Snapshot()=>Directory.GetFiles(target.Root,"*",SearchOption.AllDirectories)
                .OrderBy(path=>path).Select(path=>path+" "+Files.Hash(path)).ToArray();
            var before=Snapshot();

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
            Dictionary<string,string> Fetch(Action<string,CancellationToken> submit,CancellationToken token=default)=>
                CurseForgeHandoff.FetchAsync(state,target,release.Manifest,missing,_=>{},token,submit,0).GetAwaiter().GetResult();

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
            string imported=null;
            var complete=Fetch((path,token)=>{
                string helper=CreateProfile(InspectZip(path));
                imported=Path.Combine(helper,"mods","downloaded.jar");
                File.WriteAllText(imported,"needed");
            });
            Check(calls==3 && complete.Count==2 && complete[Files.Key("cached")]==cached &&
                complete[Files.Key("needed")]==imported,"one submission merges new and cached matches");
            Check(!File.Exists(lastZip) && File.Exists(imported),"clean up only the reference ZIP, preserving the helper profile");
            var reused=Fetch(Unexpected);
            Check(reused.Count==2 && reused[Files.Key("needed")]==imported,"skip launcher when all matches already exist");
            Check(before.SequenceEqual(Snapshot()),"handoff leaves the active profile untouched");
            Console.WriteLine("CurseForge handoff checks passed: "+checks);
        }
    }
}
