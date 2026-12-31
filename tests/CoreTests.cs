using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace ModLink
{
    internal static class CoreTests
    {
        public static void Run(string root)
        {
            int n=0;
            void Check(bool ok,string label) { if(!ok)throw new Exception(label);n++; }
            void Reject(Action act,string label) {try{act();}catch(Exception){n++;return;}throw new Exception("Accepted "+label);}
            foreach(var path in new[] {null,"","options.txt","mods/.connector/file.jar","mods/a.dll","C:/a.jar","mods/a.jar:other",
                "mods/../private.jar","config/../../mods/x.jar","/mods/a.jar","mods\\bad.jar","config/a /a.json","config/PRN.json",
                "kubejs/server_scripts/CON.js","kubejs/assets/.ssh/a.json","config/voicechat/config.json","config/CraftedCore/Cache/skin.json",
                "mods/.ignored.jar","config/client.toml","config/passWord.json","config/double//sep.toml","kubejs/probe/api.json",
                "tacz/unused.lua","tacz/pack/temp/run.lua","tacz/tacz_default_gun/assets/namespace/scripts/script.lua",
                "saves/level.dat","kubejs/server_scripts/test.cmd","kubejs_src/a.ts","mods/A~1.jar","mods/ab\u202ej.jar"})
                Check(!Policy.Allowed(path),"allowed "+path);
            foreach(var path in new[] {"mods/[1] test.jar","config/pack/mod.toml","kubejs/startup_scripts/init.js","defaultconfigs/forge-server.toml","resourcepacks/example.zip","tacz/pack/assets/namespace/scripts/state.lua"})
                Check(Policy.Allowed(path),"excluded "+path);
            Check(!Policy.ValidUrl("modrinth","https://cdn.modrinth.com.example.com/data/x.jar"),"host");
            Check(!Policy.ValidUrl("manual","file:///C:/abc"),"file URI");
            Check(!Policy.ValidUrl("modrinth","https://u@cdn.modrinth.com/data/x.jar"),"userinfo");
            Check(!Policy.ValidUrl("asset","https://example.org"),"unexpected url");
            Check(Policy.ValidWebUrl("https://github.com/login/device") &&
                Policy.ValidWebUrl("https://www.curseforge.com/minecraft/mc-mods/demo/files/1") &&
                Policy.ValidWebUrl("https://modrinth.com/mod/demo"),"web link allowed");
            foreach(var bad in new[]{null,"","file:///C:/abc","http://github.com/login/device","javascript:alert(1)",
                "https://user@github.com/login/device","https://github.com\\evil","https://github.com/a\nb"})
                Check(!Policy.ValidWebUrl(bad),"web link rejected: "+(bad??"null"));
            var game=Directory.CreateDirectory(Path.Combine(root,"game")).FullName;
            var p=Profiles.Custom(game);p.Minecraft="1.20.1";p.Loader="forge";p.LoaderVersion="47.4.0";
            Directory.CreateDirectory(Path.Combine(game,"mods"));
            string mod=Path.Combine(game,"mods","basic.jar");
            File.WriteAllText(mod,"test");
            var rows=Publisher.Restore(Profiles.Inventory(p),null);
            var m=Publisher.Prepare(p,"pack-1","My pack","P",1,"Beta",rows,CancellationToken.None);
            Check(m.Files.Single().Source=="manual","never auto-mirror a jar");
            var packet=Signing.Sign(root,m);
            var result=Signing.Verify(packet);
            Check(result.Manifest.Name=="My pack" && result.Fingerprint.Length==64,"roundtrip");
            var envelope=Json.Decode<SignedPack>(packet);
            var data=Convert.FromBase64String(envelope.Payload);data[0]^=1;
            envelope.Payload=Convert.ToBase64String(data);
            Reject(()=>Signing.Verify(Json.Encode(envelope)),"changed manifest");
            Reject(()=>Signing.Verify(new byte[Policy.MaxManifest+1]),"oversize packet");
            Reject(()=>Signing.Verify(new byte[]{}),"empty packet");
            var original=m.Files.Single();
            var prior=Json.Decode<Manifest>(Json.Encode(m));
            prior.Files[0].Source="modrinth";
            prior.Files[0].Url="https://cdn.modrinth.com/data/test/versions/a/basic.jar";
            Manifest Next()=>Publisher.Prepare(p,"pack-1","My pack","P",2,"",rows,CancellationToken.None,prior);
            Check(Next().Files.Single().Url==prior.Files[0].Url,"reuse verified source");
            var choices=Profiles.Inventory(p);
            choices.Add(new Candidate{Path="mods/skipped.jar",Suggested=true});
            choices.Add(new Candidate{Path="mods/added.jar",Suggested=true});
            var selected=Publisher.Restore(choices,prior);
            selected[1].Include=false;
            Publisher.Save(root,p,prior,"",selected);
            var pub=Publisher.Previous(root,p);
            var restored=Publisher.Restore(choices,pub.Last,pub.SkippedMods);
            Check(!restored[1].Include && restored[2].Include,"persist declined mods and suggest new ones");
            Check(Publisher.NewFiles(pub,restored).Count==0,"skip previously reviewed local choices");
            var upcoming=Publisher.Restore(choices.Concat(new[]{new Candidate{Path="config/new.toml"}}).ToList(),pub.Last,pub.SkippedMods);
            Check(Publisher.NewFiles(pub,upcoming).SetEquals(new[]{"config/new.toml"}) && !upcoming.Last().Include,"flag new configs without sharing them");
            Check(!System.Text.Encoding.UTF8.GetString(Json.Encode(pub.Last)).Contains("skipped.jar"),"reviewed exclusions stay local");
            Check(!restored.Any(r=>r.Bundle),"review permissions for each jar");
            var helps=new List<string>();
            foreach(var sample in new[]{
                new Selection{File=new Candidate{Path="mods/a.jar",Url=""}},
                new Selection{File=new Candidate{Path="mods/a.jar",Url="https://www.curseforge.com/minecraft/mc-mods/demo/files/1"}},
                new Selection{File=new Candidate{Path="mods/a.jar",Url=""},Bundle=true},
                new Selection{File=new Candidate{Path="mods/a.jar",Url="https://cdn.modrinth.com/data/demo/versions/1/a.jar"}}})
            {
                string helpText=sample.SourceHelp;
                Check(helpText.EndsWith(".") && !helpText.TrimEnd('.').Contains(". "),"one sentence source help "+sample.Method);
                helps.Add(sample.Method+"|"+helpText);
            }
            Check(helps.Select(h=>h.Split('|')[0]).Distinct().Count()==4 && helps.Select(h=>h.Split('|')[1]).Distinct().Count()==4,
                "all four source labels explained");
            Check(new[]{"Manual file","Manual link","In release","Modrinth"}.All(m=>helps.Any(h=>h.StartsWith(m+"|"))),"source label names");
            Check(new Selection{File=new Candidate{Path="mods/a.jar"},Bundle=true}.IncludeName=="Include mods/a.jar" &&
                new Selection{File=new Candidate{Path="mods/a.jar"}}.BundleName=="Bundle mods/a.jar","row accessible names");
            m.Files.Add(new PackFile{Path="mods/BASIC.jar",Sha256=original.Sha256,Source="manual",Size=4});
            Reject(()=>Signing.Sign(root,m),"case collision");
            m.Files.RemoveAt(1);
            var supplied=PlayerFiles.Match(new[]{mod},m.Files,CancellationToken.None);
            Check(supplied[original.Sha256]==mod,"manual source");
            Reject(()=>Publisher.Export(root,p,m,game,CancellationToken.None),"release inside game");
            File.WriteAllText(mod,"fake");
            Check(Next().Files.Single().Source=="manual","invalidate changed source even when size matches");
            Check(PlayerFiles.Match(new[]{mod},m.Files,CancellationToken.None).Count==0,"wrong bytes");
            Reject(()=>Publisher.Export(root,p,m,root,CancellationToken.None),"post-review mutation");
            Check(!Directory.EnumerateDirectories(root,".preparing-*").Any(),"cleanup");
            Console.WriteLine("Core checks passed: "+n);
        }
    }
}
