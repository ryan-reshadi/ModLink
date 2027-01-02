using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace ModLink
{
    internal static class PublishRulesTests
    {
        public static void Run(string root)
        {
            int checks=0;
            void Check(bool ok,string label) { if(!ok)throw new Exception("Publisher rules: "+label);checks++; }
            void Reject(Action action,string label)
            {
                try { action(); }
                catch(Exception e) when(e is InvalidDataException || e is FileNotFoundException) { checks++;return; }
                throw new Exception("Unexpectedly accepted "+label);
            }
            Profile ProfileAt(string name)
            {
                var p=Profiles.Custom(Directory.CreateDirectory(Path.Combine(root,name)).FullName);
                p.Minecraft="1.21";p.Loader="fabric";p.LoaderVersion="0.16.0";
                return p;
            }
            void Write(string path,string text)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path,text,new UTF8Encoding(false));
            }
            const string id="demo-pack", helper="mods/addon.jar", dependency="mods/base.jar";
            const string script="kubejs/server_scripts/app.js", excluded="kubejs/assets/generated/";
            const string first="adminOnly();\ninternalNote();\n", second="privateCleanup();\n";
            const string source="start();\n"+first+"play();\n"+second+"finish();\n";
            const string clean="start();\nplay();\nfinish();\n";
            var host=ProfileAt("host");var player=ProfileAt("player");
            string Host(string relative)=>Path.Combine(host.Root,relative);
            var token=CancellationToken.None;
            Write(Host(script),source);
            Write(Host(excluded+"data.json"),"{}");
            Write(Host(dependency),"base");
            Write(Path.Combine(player.Root,dependency),"base");
            List<Selection> Scan()=>Publisher.SelectFiles(root,host,Publisher.Previous(root,host),Profiles.Inventory(host));
            Manifest Prepare(List<Selection> rows,int version)=>Publisher.Prepare(host,id,"Demo","Tester",version,"",rows,token);
            string Export(Manifest m)=>Publisher.Export(root,host,m,root,token);
            var ordinary=Scan();
            Check(ordinary.All(r=>r.CanSelect && r.CanBundle) && ordinary.Any(r=>r.Path.StartsWith(excluded)) &&
                !ordinary.Single(r=>r.Path==dependency).Bundle,"normal profile defaults");
            Publisher.Save(root,host,Prepare(ordinary,1),"tester/demo",ordinary);

            PublishRules.PrivateBlock Block(string s)=>new PublishRules.PrivateBlock {
                FirstLineHash=Files.Key(s.Split('\n')[0]),Lines=s.Count(c=>c=='\n'),Hash=Files.Key(s)
            };
            var rules=new PublishRules {
                PackId=id,HelperPath=helper,HelperHash=Files.Key("addon"),DependencyPath=dependency,
                DependencyHash=Files.Key("base"),ExcludeFolder=excluded,ScriptPath=script,
                PrivateBlocks=new List<PublishRules.PrivateBlock>{Block(first),Block(second)},
                RejectText=new List<string>{"adminOnly","privateCleanup"}
            };
            string folder=PublishRules.Folder(root,host),jar=Path.Combine(folder,"helper.jar");
            Json.Write(Path.Combine(folder,"rules.json"),rules);
            Reject(()=>Scan(),"missing helper");
            Write(jar,"other");Reject(()=>Scan(),"changed helper");
            Write(jar,"addon");
            File.Delete(Host(dependency));Reject(()=>Scan(),"missing dependency");
            Write(Host(dependency),"else");Reject(()=>Scan(),"changed dependency");
            Write(Host(dependency),"base");
            foreach(var bad in new[]{source.Replace(second,""),source+first,source.Replace("internalNote","renamed"),source+"ADMINONLY();"})
            {
                Write(Host(script),bad);
                Reject(()=>Scan(),"missing, repeated, edited or leaked private content");
            }
            Write(Host(script),source);
            Reject(()=>Export(Prepare(ordinary,2)),"export bypassing rules");
            string copy=Host("kubejs/server_scripts/backup.js");
            Write(copy,source);
            var duplicates=Scan();
            duplicates.ForEach(r=>r.Include=true);
            Reject(()=>Export(Prepare(duplicates,2)),"private commands copied into another script");
            File.Delete(copy);
            var reviewed=Prepare(Scan(),2);
            Write(Host(script),"change();\n"+source);
            Reject(()=>Export(reviewed),"script changed after review");

            for(int version=2;version<=3;version++)
            {
                bool grouped=version==3;
                string original=grouped?"\uFEFFnewPublic();\r\n"+source.Replace("\n","\r\n"):source;
                string expected=grouped?"newPublic();\n"+clean:clean;
                Write(Host(script),original);
                if(grouped)
                {
                    for(int i=0;i<24;i++)Write(Host($"kubejs/assets/files/{i}.json"),$"[{i}]");
                    Write(Host("mods/extra.jar"),"extra");
                }
                var rows=Scan();
                rows.ForEach(r=>{r.Include=false;r.Bundle=false;});
                Check(rows.Where(r=>r.Include).Select(r=>r.Path).OrderBy(s=>s).SequenceEqual(new[]{script,helper,dependency}) &&
                    !rows.Any(r=>r.Path.StartsWith(excluded)),"locked selections after clearing");
                Check(rows.Where(r=>r.Bundle).All(r=>!r.CanBundle && !r.CanSelect) &&
                    rows.Count(r=>r.Bundle)==2 && !rows.Single(r=>r.Path==dependency).Bundle,"only release copies auto-bundle");
                foreach(var row in rows.Where(r=>r.CanSelect))row.Include=row.Bundle=true;
                var m=Prepare(rows,version);
                Check(m.RequiresRules && m.Files.Single(f=>f.Path==script).Sha256==Files.Key(expected),"review uses public bytes");
                var output=Export(m);
                var signed=Signing.Open(Path.Combine(output,"pack.json"));
                Check(signed.Manifest.Format==(grouped?2:1) && !signed.Manifest.RequiresRules &&
                    !Encoding.UTF8.GetString(Json.Encode(signed.Manifest)).Contains("RequiresRules"),"private metadata stays local");
                if(grouped)Check(new[]{helper,script}.All(path=>m.Blocks.Any(b=>b.Members.Any(i=>m.Files[i].Path==path))),"both outputs grouped");
                Sync.Apply(root,player,signed,Sync.Preview(root,player,signed),(f,d)=>PlayerFiles.Local(output,f,d),null);
                Check(File.ReadAllText(Path.Combine(player.Root,script))==expected &&
                    File.ReadAllText(Path.Combine(player.Root,helper))=="addon","signed install contains only public content");
                Check(Files.Hash(Host(script))==Files.Key(original) && !File.Exists(Host(helper)),"host untouched");
                Publisher.Save(root,host,m,"tester/demo",rows);
                var saved=Publisher.Previous(root,host);
                Check(saved.RequiresRules && saved.Last.Version==version && saved.Last.Files.Single(f=>f.Path==helper).Source=="asset",
                    "release history retains protections");
            }
            string config=Path.Combine(folder,"rules.json");
            rules.CustomBuildRoot="../projects";
            Json.Write(config,rules);
            Reject(()=>Scan(),"build root outside the profile");
            rules.CustomBuildRoot="projects";
            rules.ApprovedJarHashes=new List<string>{Files.Key("approved")};
            rules.OwnedCurseForgeProjects=new List<int>{11};
            Json.Write(config,rules);
            const string build="projects/widget/build/libs/",local="widget-1.jar";
            Write(Host(build+local),"build1");Write(Host("mods/"+local),"build1");
            Write(Host(build+"other.jar"),"aaaa");Write(Host("mods/other.jar"),"bbbb");
            Write(Host("mods/pinned.jar"),"approved");
            Write(Host("mods/owned.jar"),"owned");Write(Host("mods/external.jar"),"external");
            List<Selection> ScanMods()
            {
                var files=Profiles.Inventory(host);
                void Link(string name,int project)
                {
                    var file=files.Single(f=>f.Path=="mods/"+name+".jar");
                    file.MatchedHash=Files.Hash(Host(file.Path));
                    file.CurseForge=new CurseReference{Project=project,File=project};
                    file.Url="https://www.curseforge.com/minecraft/mc-mods/demo/files/"+project;
                }
                Link("owned",11);Link("external",12);Link("pinned",13);
                return Publisher.SelectFiles(root,host,Publisher.Previous(root,host),files);
            }
            const string omitted="kubejs/client_scripts/omitted.js";
            Write(Host(omitted),"debug();");
            var mods=ScanMods();
            Check(!mods.Single(r=>r.Path==omitted).Include,"new scripts require opt-in");
            Selection Mod(string name)=>mods.Single(r=>r.Path=="mods/"+name);
            bool Automatic(Selection r)=>r.CustomJar && r.Include && r.CanSelect && r.Bundle && !r.CanBundle;
            Check(Automatic(Mod(local)) && Automatic(Mod("owned.jar")) && Automatic(Mod("pinned.jar")),
                "build, owned project and approved hash auto-bundle");
            Check(new[]{"other.jar","external.jar","extra.jar"}.Select(Mod).All(r=>!r.CustomJar && !r.Bundle && r.CanBundle),
                "mismatched build, unrelated project and previously manual bundle stay unapproved");
            Mod(local).Include=false;
            Check(!Prepare(mods,4).Files.Any(f=>f.Path=="mods/"+local),"custom mod can be excluded");
            Mod(local).Include=true;Mod(local).Bundle=false;
            Write(Host("mods/"+local),"edited");
            try { Prepare(mods,4);throw new Exception("Accepted same-size replacement after scan"); }
            catch(IOException) { checks++; }
            Write(Host("mods/"+local),"build1");
            Mod("extra.jar").Bundle=true;
            var next=Prepare(mods,4);
            Check(next.Files.Single(f=>f.Path=="mods/"+local).Source=="asset" &&
                next.Files.Single(f=>f.Path=="mods/external.jar").CurseForge?.Project==12,"locked bundle and unchanged reference");
            Publisher.Save(root,host,next,"tester/demo",mods);
            Write(Host(build+local),"rebuilt");
            Write(Host(build+"widget-2.jar"),"build2");Write(Host("mods/widget-2.jar"),"build2");
            mods=ScanMods();
            Check(Automatic(Mod(local)) && Automatic(Mod("widget-2.jar")) && !Mod("extra.jar").Bundle,
                "only verified hashes persist, new build version recognized");
            Write(Host("mods/"+local),"edited");
            mods=ScanMods();
            Check(!Mod(local).Bundle && !Mod(local).CustomJar,"prior approval does not follow a replaced file");

            rules.AutoIncludeKubeJsScripts=true;
            Json.Write(config,rules);
            const string optional="kubejs/server_scripts/optional.js",data="kubejs/data/demo/new.json";
            var scripts=new[]{"kubejs/client_scripts/display.js","kubejs/startup_scripts/items.js",
                "kubejs/server_scripts/games/round.js"};
            foreach(string path in scripts)Write(Host(path),"play();");
            Write(Path.Combine(player.Root,scripts[0]),"play();");
            Check(!Publisher.SelectFiles(root,player,Publisher.Previous(root,player),Profiles.Inventory(player))
                .Single(r=>r.Path==scripts[0]).Include,"unconfigured profile still leaves scripts unselected");
            Write(Host(data),"{}");Write(Host(optional),"ADMINONLY();");
            var selections=ScanMods();
            Selection Row(string path)=>selections.Single(r=>r.Path==path);
            Check(scripts.Concat(new[]{optional}).Select(Row).All(r=>r.Include && r.Bundle && r.CanSelect) &&
                !Row(omitted).Include && !Row(data).Include,"only unseen scripts default to included and bundled");
            Reject(()=>Export(Prepare(selections,5)),"private text in an automatically selected script");
            Row(optional).Include=false;
            var release=Prepare(selections,5);
            var published=Signing.Open(Path.Combine(Export(release),"pack.json")).Manifest;
            Check(scripts.All(path=>published.Files.Any(f=>f.Path==path && f.Source=="asset" && f.Sha256==Files.Key("play();"))) &&
                published.Files.Single(f=>f.Path==script).Sha256==Files.Key("newPublic();\n"+clean) &&
                !published.Files.Any(f=>f.Path==optional || f.Path==omitted || f.Path==data),"signed scripts retain privacy filters");
            Publisher.Save(root,host,release,"tester/demo",selections);
            selections=ScanMods();
            Check(!Row(optional).Include && !Row(omitted).Include && scripts.Select(Row).All(r=>r.Include && r.Bundle),
                "script selections and explicit exclusions survive the next scan");
            Check(Row("mods/external.jar").Method=="CurseForge","verified launcher reference is distinct from a manual link");
            foreach(string contents in new[]{"base","addon","approved","owned","external"})
                Write(Path.Combine(folder,"approved-bundles",Files.Key(contents)+".txt"),"Example license");
            selections=ScanMods();
            Check(selections.Where(r=>r.Required || r.CustomJar).All(r=>!r.ApprovedBundle) &&
                selections.Single(r=>r.ApprovedBundle).Path=="mods/external.jar","rules and custom ownership take precedence");
            Row("mods/external.jar").Bundle=false;
            Check(Row("mods/external.jar").Method=="CurseForge" &&
                Prepare(selections,6).Files.Single(f=>f.Path=="mods/external.jar").CurseForge?.Project==12,
                "clearing Bundle retains the exact launcher reference");
            Directory.Move(folder,folder+"-offline");
            Write(Path.Combine(folder,"approved-bundles",Files.Key("base")+".txt"),"Example license");
            Reject(()=>Scan(),"lost rule directory after publishing");

            var creator=ProfileAt("licenses");var recipient=ProfileAt("recipient");
            const string mod="mods/example.jar", bytes="original", zip="resourcepacks/example.zip";
            const string license="Copyright © Example\r\nPermission to share this file.\r\n";
            const string cdn="https://cdn.modrinth.com/data/abc/versions/def/example.jar";
            string hash=Files.Key(bytes), companion="config/modlink/licenses/"+hash+".txt";
            string receipt=Path.Combine(PublishRules.Folder(root,creator),"approved-bundles",hash+".txt");
            string Game(string path)=>Path.Combine(creator.Root,path);
            List<Selection> Choices()=>Publisher.SelectFiles(root,creator,Publisher.Previous(root,creator),Profiles.Inventory(creator));
            Manifest Review(List<Selection> rows,int version=1)=>Publisher.Prepare(creator,"licenses","Demo","Tester",version,"",rows,token);
            string Send(Manifest pack)=>Publisher.Export(root,creator,pack,root,token);
            Write(Game(mod),bytes);Write(Game(zip),bytes);
            Write(Game(companion),license);
            var unapproved=Choices();
            Check(!unapproved.Any(r=>r.ApprovedBundle || r.Bundle || r.Path==companion),
                "a downloaded notice never grants permission or becomes a local receipt");
            unapproved.Single(r=>r.Path==mod).File.Url=cdn;
            Publisher.Save(root,creator,Review(unapproved),"tester/licenses",unapproved);
            Write(receipt,license);
            var approved=Choices();
            var choice=approved.Single(r=>r.Path==mod);
            Check(choice.Include && choice.CanSelect && choice.CanBundle && choice.Bundle && choice.ApprovedBundle &&
                choice.Method=="Approved bundle" && !approved.Single(r=>r.Path==zip).Bundle,
                "standalone approval defaults on only for a matching mod");
            Reject(()=>Review(approved),"colliding game file at generated notice path");
            File.Delete(Game(companion));
            choice.Bundle=false;
            Check(choice.Method=="Modrinth" && Review(approved).Files.Single().Url==cdn,
                "clearing Bundle restores a previously verified Modrinth URL");
            choice.Bundle=true;choice.Include=false;
            approved.Single(r=>r.Path==zip).Include=true;
            Check(Review(approved).Files.Single().Path==zip,"deselecting an approved mod also drops its notice");
            approved=Choices();
            var prepared=Review(approved);
            Write(Game(mod),"replaced");
            try { Review(approved);throw new Exception("Accepted changed approved mod after scan"); }
            catch(IOException) { checks++; }
            try { Send(prepared);throw new Exception("Exported changed approved mod after review"); }
            catch(IOException) { checks++; }
            Check(!Choices().Single(r=>r.Path==mod).Bundle,"a replaced binary loses its approval");
            Write(Game(mod),bytes);
            Write(receipt,"Updated license");
            Reject(()=>Review(approved),"receipt changed after scan");
            Reject(()=>Send(prepared),"receipt changed after review");
            File.Delete(receipt);
            Reject(()=>Send(prepared),"withdrawn approval");
            Check(!Choices().Single(r=>r.Path==mod).Bundle,"existing release history is not permission");
            foreach(string bad in new[]{""," \n","invalid\0contents",new string('x',65537)})
            {
                Write(receipt,bad);
                Reject(()=>Choices(),"invalid or oversized license");
            }
            File.WriteAllBytes(receipt,new byte[]{0xC3,0x28});
            Reject(()=>Choices(),"invalid UTF-8 license");
            Write(receipt,license);
            prepared.Files.RemoveAll(f=>f.Path==companion);
            Reject(()=>Send(prepared),"notice removed after review");
            Write(Game("mods/duplicate.jar"),bytes);
            Reject(()=>Review(Choices()),"two bundled mods generating the same notice path");
            File.Delete(Game("mods/duplicate.jar"));
            for(int version=1;version<=2;version++)
            {
                bool grouped=version==2;
                if(grouped)for(int n=0;n<24;n++)Write(Game("config/"+n+".txt"),n.ToString());
                var rows=Choices();
                foreach(var row in rows.Where(r=>r.Path.StartsWith("config/")))row.Include=true;
                var pack=Review(rows,version);
                var output=Send(pack);
                var signed=Signing.Open(Path.Combine(output,"pack.json"));
                var notice=signed.Manifest.Files.Single(f=>f.Path==companion);
                string expected="example.jar\n\n"+license;
                Check(notice.Source=="asset" && notice.Sha256==Files.Key(expected) &&
                    signed.Manifest.Files.Single(f=>f.Path==mod).Sha256==hash && signed.Manifest.BundleApprovals.Count==0,
                    "the license travels in the signed pack and the local receipt stays private");
                Check(grouped ? pack.Blocks.Any(b=>b.Members.Any(i=>pack.Files[i].Path==companion)) :
                    File.Exists(Path.Combine(output,notice.AssetName)),"grouped and single notices");
                Sync.Apply(root,recipient,signed,Sync.Preview(root,recipient,signed),(f,d)=>PlayerFiles.Local(output,f,d),null);
                Check(File.ReadAllText(Path.Combine(recipient.Root,companion))==expected &&
                    File.ReadAllText(Path.Combine(recipient.Root,mod))==bytes && !File.Exists(Game(companion)),
                    "player receives exact mod and complete notice without writing to the publisher profile");
                Publisher.Save(root,creator,pack,"tester/licenses",rows);
                Check(!Publisher.Previous(root,creator).RequiresRules,"approval-only profiles do not require custom rules");
            }
            Console.WriteLine("Publisher rule checks passed: "+checks);
        }
    }
}
