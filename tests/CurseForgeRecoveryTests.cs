using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace ModLink
{
    internal static class CurseForgeRecoveryTests
    {
        internal static void Run(string root)
        {
            int checks=0;
            void Check(bool ok,string what)
            {
                if(!ok)throw new Exception("CurseForge recovery failed: "+what);
                checks++;
            }
            string Put(string file,string text)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                File.WriteAllText(file,text);
                return file;
            }
            string game=Path.Combine(root,"minecraft"),instances=Path.Combine(game,"Instances");
            string Instance(string name)
            {
                string folder=Path.Combine(instances,name);
                Put(Path.Combine(folder,"minecraftinstance.json"),"{\"gameVersion\":\"1.20.1\"}");
                return folder;
            }
            var target=Profiles.Inspect(Instance("original"));
            var pack=new Manifest { PackId="sample-game",Name="Sample",Version=1,Publisher="Demo",
                Minecraft="1.20.1",Loader="forge",LoaderVersion="47.4.0" };
            foreach(string value in new[]{"one","two","zip","alt","bad","own","web","raw","old","off"})
            {
                int id=pack.Files.Count+1;
                pack.Files.Add(new PackFile{Path="mods/"+value+".jar",Size=3,Sha256=Files.Key(value),
                    Source=value=="web"?"modrinth":"manual",
                    Url=value=="web"?"https://cdn.modrinth.com/data/web/versions/v/web.jar":
                        value=="raw"?"":"https://www.curseforge.com/minecraft/mc-mods/"+value+"/files/"+id,
                    CurseForge=value=="raw"?null:new CurseReference{Project=id,File=id}});
            }
            var manifest=Signing.Verify(Signing.Sign(root,pack)).Manifest;
            // The plan lacks import IDs. Even a changed request must be bound to the release.
            var missing=manifest.Files.Where(f=>f.Path!="mods/off.jar").Select(f=>new PackFile{
                Path=f.Path,Sha256=f.Path=="mods/old.jar"?Files.Key("alt"):f.Sha256,Source="manual"}).ToList();
            Dictionary<string,string> Find(string name=null) =>
                CurseForgeRecovery.Find(target,manifest,missing,CancellationToken.None,name);
            const string helper="test-missing-1234";
            string first=Path.Combine(Instance(helper),"mods");
            string second=Path.Combine(Instance(helper+" (12)"),"mods");
            string other=Path.Combine(Instance(helper+" (copy)"),"mods");
            string one=Put(Path.Combine(first,"renamed.JAR"),"one");
            string two=Put(Path.Combine(second,"second.jar"),"two");
            string zip=Put(Path.Combine(game,"Downloads","cached.jar"),"zip");
            string alt=Put(Path.Combine(other,"different.jar"),"alt");
            Put(Path.Combine(target.Root,"mods","mine.jar"),"own");
            Put(Path.Combine(instances,"no-marker","mods","bad.jar"),"bad");
            Put(Path.Combine(game,"Downloads","nested","bad.jar"),"bad");
            Put(Path.Combine(first,"nested","bad.jar"),"bad");
            Put(Path.Combine(first,"bad.jar.disabled"),"bad");
            Put(Path.Combine(first,"bad.jar"),"xxx");
            foreach(string value in new[]{"raw","web","old","off"})Put(Path.Combine(first,value+".jar"),value);

            var all=Find();
            Check(all.Count==4 && all[Files.Key("one")]==one && all[Files.Key("two")]==two &&
                all[Files.Key("zip")]==zip && all[Files.Key("alt")]==alt,"only eligible top-level originals, excluding target");
            var scoped=Find(helper);
            Check(scoped.Count==2 && scoped.ContainsValue(one) && scoped.ContainsValue(two),
                "poll only the exact helper and numeric duplicate names");
            Check(Find("test-missing-.*").Count==0 && Find("original").Count==0,"literal polling scope and target exclusion");
            using(File.Open(one,FileMode.Open,FileAccess.Read,FileShare.None))
                Check(Find(helper).Single().Value==two,"a locked download leaves other matches usable");
            Check(Find(helper).Count==2,"completed download picked up on retry");
            target.Launcher="Custom";
            Check(Find().Count==0,"custom profile never enables discovery");
            target.Launcher="CurseForge";
            target.Root=Path.Combine(game,"other","target");
            Put(Path.Combine(target.Root,"minecraftinstance.json"),"{}");
            Put(Path.Combine(game,"other","sibling","minecraftinstance.json"),"{}");
            Put(Path.Combine(game,"other","sibling","mods","extra.jar"),"one");
            Check(Find().Count==0,"only a direct child of Instances may search siblings");
            bool cancelled=false;
            try { CurseForgeRecovery.Find(target,manifest,missing,new CancellationToken(true)); }
            catch(OperationCanceledException){cancelled=true;}
            Check(cancelled,"cancellation propagates");
            Console.WriteLine("CurseForge recovery checks passed: "+checks);
        }
    }
}
