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
            Directory.Move(folder,folder+"-offline");
            Reject(()=>Scan(),"lost rule directory after publishing");
            Console.WriteLine("Publisher rule checks passed: "+checks);
        }
    }
}
