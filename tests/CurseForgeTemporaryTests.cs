using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace ModLink
{
    internal static class CurseForgeTemporaryTests
    {
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
        static extern bool CreateHardLink(string link,string existing,IntPtr security);

        // Synthetic import shaped like the standalone launcher. The caller
        // supplies only the JARs actually produced by its simulated download.
        internal static string CreateImportedProfile(string instances,string zip,IEnumerable<PackFile> expected)
        {
            using var archive=ZipFile.OpenRead(zip);
            using var reader=new StreamReader(archive.GetEntry("manifest.json").Open());
            var parser=new JavaScriptSerializer();
            var manifest=(Map)parser.DeserializeObject(reader.ReadToEnd());
            var game=(Map)manifest["minecraft"];
            var loader=(Map)((object[])game["modLoaders"]).Single();
            string name=(string)manifest["name"],guid=Guid.NewGuid().ToString("D");
            if(!Regex.IsMatch(name,@"\AModLink-[0-9a-f]{24,}\z"))throw new Exception("Unexpected import name.");
            string path=Path.Combine(instances,name);
            if(Directory.Exists(path))throw new Exception("Duplicate temporary profile.");
            foreach(string dir in new[]{"mods","resourcepacks","saves"})Directory.CreateDirectory(Path.Combine(path,dir));
            File.WriteAllText(Path.Combine(path,".curseclient"),guid);
            var imported=((object[])manifest["files"]).Cast<Map>().Select(r=>(int)r["projectID"]).ToList();
            File.WriteAllText(Path.Combine(path,"minecraftinstance.json"),parser.Serialize(new {
                name,guid,installPath=path+"\\",gameTypeID=432,gameVersion=game["version"],manifest,
                isUnlocked=true,isEnabled=true,isValid=true,isVanilla=false,baseModLoader=new { name=loader["id"] },
                playedCount=0,timePlayed=0,lastPlayed="0001-01-01T00:00:00",installDate=DateTime.UtcNow.ToString("o"),
                projectID=0,fileID=0,installedModpack=(string)null,wasNameManuallyChanged=false,
                wasGameVersionTypeIdManuallyChanged=false,isMemoryOverride=false,javaArgsOverride=(string)null,
                customAuthor=(string)null,groupId=(string)null,profileImagePath=(string)null,
                preferenceModdingFolderPath=(string)null,modpackOverrides=Array.Empty<object>(),
                syncProfile=new {PreferenceEnabled=false,PreferenceAutoSync=true,SyncProfileID=0,SavedVariablesProfile=(string)null},
                installedAddons=expected.Where(f=>f.CurseForge!=null && imported.Contains(f.CurseForge.Project))
                    .Select(f=>new { addonID=f.CurseForge.Project,isEnabled=true,installedFile=new {
                        projectId=f.CurseForge.Project,id=f.CurseForge.File,fileName=Path.GetFileName(f.Path) } }).ToArray()
            }));
            return path;
        }

        internal static void Run(string root)
        {
            int checks=0;
            void Check(bool ok,string message)
            {
                if(!ok)throw new Exception("Temporary profile test: "+message);
                checks++;
            }
            string game=Path.Combine(root,"minecraft"),instances=Path.Combine(game,"Instances");
            string targetPath=Directory.CreateDirectory(Path.Combine(instances,"Original")).FullName;
            File.WriteAllText(Path.Combine(targetPath,"minecraftinstance.json"),"{\"gameVersion\":\"1.20.1\"}");
            var target=Profiles.Inspect(targetPath);
            string cache=Directory.CreateDirectory(Path.Combine(root,"state","curseforge-files")).FullName;
            var m=new Manifest{PackId="test-pack",Version=1,Name="Fixture",Publisher="Fixture",
                Minecraft="1.20.1",Loader="forge",LoaderVersion="47.4.0"};
            var cached=new Dictionary<string,string>();
            foreach(string text in new[]{"first","other"})
            {
                int id=m.Files.Count+1;
                string hash=Files.Key(text);
                m.Files.Add(new PackFile{Source="manual",Path="mods/"+text+".jar",Size=text.Length,Sha256=hash,
                    Url="https://www.curseforge.com/minecraft/mc-mods/"+text+"/files/"+id,
                    CurseForge=new CurseReference{Project=id+10,File=id}});
                cached[hash]=Path.Combine(cache,hash+".jar");
                File.WriteAllText(cached[hash],text);
            }
            var receipts=new HashSet<string>();
            (CurseForgeTemporary Receipt,string Path) Import()
            {
                var temp=CurseForgeTemporary.Reserve(target,m,m.Files);
                Check(receipts.Add(temp.Name) && !Directory.Exists(Path.Combine(instances,temp.Name)),"fresh reservation");
                string zip=Path.Combine(root,temp.Name+".zip");
                File.WriteAllBytes(zip,CurseForgeImport.Build(m,m.Files,temp.Name));
                string path=CreateImportedProfile(instances,zip,m.Files);
                foreach(var row in m.Files)File.Copy(cached[row.Sha256],Path.Combine(path,row.Path));
                return (temp,path);
            }
            string[] Snapshot(string path)=>Directory.EnumerateFileSystemEntries(path,"*",SearchOption.AllDirectories)
                .OrderBy(f=>f).Select(f=>Directory.Exists(f)?f:f+" "+Files.Hash(f)).ToArray();
            var sibling=Import();
            var before=Snapshot(sibling.Path);
            var fresh=Import();
            Check(fresh.Receipt.TryRemove(cached) && !Directory.Exists(fresh.Path),"remove the verified import");
            Check(!fresh.Receipt.TryRemove(cached) && before.SequenceEqual(Snapshot(sibling.Path)) &&
                Directory.Exists(targetPath) && cached.All(f=>Files.Hash(f.Value)==f.Key),"one-shot, preserve target, siblings and cache");
            void Preserve(string reason,Action<string,Dictionary<string,string>> change)
            {
                var test=Import();
                var copies=new Dictionary<string,string>(cached);
                change(test.Path,copies);
                var snapshot=Snapshot(test.Path);
                Check(!test.Receipt.TryRemove(copies) && snapshot.SequenceEqual(Snapshot(test.Path)),reason);
            }
            string hash1=m.Files[0].Sha256;
            Preserve("missing cache",(_,c)=>c.Remove(hash1));
            Preserve("bad cached copy",(_,c)=>c[hash1]=cached[m.Files[1].Sha256]);
            Preserve("helper is not a cache",(p,c)=>c[hash1]=Path.Combine(p,m.Files[0].Path));
            Preserve("modified JAR",(p,_)=>File.WriteAllText(Path.Combine(p,m.Files[0].Path),"wrong"));
            Preserve("added root data",(p,_)=>File.WriteAllText(Path.Combine(p,"options.txt"),"mine"));
            Preserve("world data",(p,_)=>Directory.CreateDirectory(Path.Combine(p,"saves","World")));
            Preserve("extra resource",(p,_)=>File.WriteAllText(Path.Combine(p,"resourcepacks","own.zip"),"mine"));
            Preserve("extra mod",(p,_)=>File.WriteAllText(Path.Combine(p,"mods","extra.jar.disabled"),"mine"));
            Preserve("different GUID",(p,_)=>File.WriteAllText(Path.Combine(p,".curseclient"),Guid.NewGuid().ToString("D")));
            Preserve("malformed metadata",(p,_)=>File.WriteAllText(Path.Combine(p,"minecraftinstance.json"),"{"));
            void Edit(string reason,Action<Map> change)=>Preserve(reason,(p,_)=>{
                string metadata=Path.Combine(p,"minecraftinstance.json");
                var parser=new JavaScriptSerializer();
                var data=(Map)parser.DeserializeObject(File.ReadAllText(metadata));
                change(data);
                File.WriteAllText(metadata,parser.Serialize(data));
            });
            Edit("renamed",d=>d["name"]="Changed");
            Edit("played",d=>d["playedCount"]=1);
            Edit("missing required property",d=>d.Remove("timePlayed"));
            Edit("stale creation",d=>d["installDate"]="2001-01-01T00:00:00Z");
            Edit("custom settings",d=>d["javaArgsOverride"]="-Xmx1G");
            Edit("incorrect path",d=>d["installPath"]=targetPath);
            Edit("linked sync",d=>((Map)d["syncProfile"])["PreferenceEnabled"]=true);
            Edit("different import",d=>((Map)((object[])((Map)d["manifest"])["files"])[0])["fileID"]=99);
            Edit("different installed mod",d=>((Map)((object[])d["installedAddons"])[0])["addonID"]=99);
            var locked=Import();
            using(File.Open(Path.Combine(locked.Path,m.Files[0].Path),FileMode.Open,FileAccess.Read,FileShare.None))
                Check(!locked.Receipt.TryRemove(cached) && Directory.Exists(locked.Path),"locked profile preserved");
            var linked=Import();
            var external=Path.Combine(root,"other-original.jar");
            if(CreateHardLink(external,Path.Combine(linked.Path,m.Files[0].Path),IntPtr.Zero))
                Check(!linked.Receipt.TryRemove(cached) && File.Exists(external) && Directory.Exists(linked.Path),
                    "a hard link blocks cleanup on filesystems that support it");
            var suffixed=Import();
            Directory.Move(suffixed.Path,suffixed.Path+" (1)");
            Check(!suffixed.Receipt.TryRemove(cached) && Directory.Exists(suffixed.Path+" (1)"),"no suffix cleanup");
            Check(!Directory.EnumerateDirectories(game,".modlink-import-*").Any(),"no quarantine left");
            Console.WriteLine("Temporary profile checks passed: "+checks);
        }
    }
}
