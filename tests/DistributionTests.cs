using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace ModLink
{
    internal static class DistributionTests
    {
        sealed class Lookup : HttpMessageHandler
        {
            public int Calls;
            public Func<string[],string> Reply;
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
            {
                Calls++;
                var body=new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(await request.Content.ReadAsStringAsync());
                var hashes=((System.Collections.IEnumerable)body["hashes"]).Cast<string>().ToArray();
                return new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(Reply(hashes))};
            }
        }

        public static void Run(string root)
        {
            int checks=0;
            void Check(bool ok,string message)
            {
                if(!ok)throw new Exception("Distribution test failed: "+message);
                checks++;
            }
            const string cdn="https://cdn.modrinth.com/data/demo/versions/test/matched.jar";
            const string old="https://cdn.modrinth.com/data/demo/versions/test/existing.jar";
            var profile=new Profile{Root=root,Minecraft="1.20.1",Loader="forge",LoaderVersion="47.4.0"};
            Directory.CreateDirectory(Path.Combine(root,"mods"));
            var rows=new List<Selection>();
            var sizes=new Dictionary<string,long>();
            string Add(string name,int id=0,bool bundle=false)
            {
                string path="mods/"+name+".jar",file=Path.Combine(root,path);
                File.WriteAllText(file,name);
                rows.Add(new Selection{Include=true,Bundle=bundle,File=new Candidate{
                    Path=path,Size=new FileInfo(file).Length,MatchedHash=Files.Hash(file),
                    Url="https://www.curseforge.com/minecraft/mc-mods/"+name+"/files/"+(100+id),
                    CurseForge=id==0?null:new CurseReference{Project=id,File=100+id}
                }});
                using var hash=SHA512.Create();
                var digest=Files.Hex(hash.ComputeHash(File.ReadAllBytes(file)));
                sizes[digest]=rows.Last().File.Size;
                return digest;
            }
            Manifest Prepare(Manifest previous=null)=>Publisher.Prepare(profile,"demo-pack","Demo","Author",2,"",rows,CancellationToken.None,previous);
            string Resolve(Manifest m,Lookup fake,CancellationToken token=default)=>
                Distribution.ResolveAsync(profile,m,token,fake).GetAwaiter().GetResult();
            string Match(string key,long? size=null)=>new JavaScriptSerializer().Serialize(new Dictionary<string,object>{
                [key]=new { files=new[]{new { hashes=new { sha512=key },url=cdn,size=size??sizes[key] }} }
            });

            Add("unlisted");
            Add("bundled",1,true);
            Add("existing",2);
            var prior=Prepare();
            var direct=prior.Files.Single(f=>f.Path=="mods/existing.jar");
            direct.Source="modrinth";
            direct.Url=old;
            var unused=new Lookup();
            Check(Resolve(Prepare(prior),unused)==null && unused.Calls==0,"skip lookup when all routes are known or private");

            string hit=Add("matched",3),miss=Add("unmatched",4);
            var release=Prepare(prior);
            var fake=new Lookup{Reply=hashes=>{
                Check(hashes.Length==2 && hashes.Contains(hit) && hashes.Contains(miss),"only unresolved public JAR hashes");
                return Match(hit);
            }};
            Check(Resolve(release,fake)==null && fake.Calls==1,"successful automatic lookup");
            var match=release.Files.Single(f=>f.Path=="mods/matched.jar");
            Check(match.Source=="modrinth" && match.Url==cdn && match.Sha256==Files.Key("matched") &&
                match.CurseForge.Project==3 && match.CurseForge.File==103,"preserve exact digest and launcher IDs");
            Check(release.Files.Single(f=>f.Path=="mods/existing.jar").Url==old &&
                release.Files.Single(f=>f.Path=="mods/bundled.jar").Source=="asset" &&
                CurseForgeImport.CountMissing(release,release.Files)==1,"keep bundles and direct URLs, offer launcher for the miss");
            var standalone=Prepare(prior);
            var original=Json.Encode(standalone);
            Check(Resolve(standalone,new Lookup{Reply=_=>"{}"})==null && original.SequenceEqual(Json.Encode(standalone)),
                "an empty successful response preserves fallback routes");
            Check(Resolve(standalone,new Lookup{Reply=_=>Match(hit,99)})==null && original.SequenceEqual(Json.Encode(standalone)),
                "a conflicting size cannot become a direct download");
            void Fallback(Lookup handler,string label)
            {
                Check(!string.IsNullOrWhiteSpace(Resolve(standalone,handler)) && original.SequenceEqual(Json.Encode(standalone)),label);
            }
            Fallback(new Lookup{Reply=_=>"{"},"malformed response warns and preserves manifest");
            Fallback(new Lookup{Reply=_=>throw new TaskCanceledException()},"timeout warns and preserves manifest");
            for(int i=0;i<Modrinth.BatchSize;i++)Add("extra"+i,5+i);
            standalone=Prepare(prior);
            original=Json.Encode(standalone);
            var offline=new Lookup();
            offline.Reply=hashes=>offline.Calls==1?Match(hashes.First()):throw new HttpRequestException();
            Fallback(offline,"second batch failure discards even the first batch of matches");
            Check(offline.Calls==2,"failure took place after a successful batch");

            var blocked=new Lookup();
            try { Resolve(standalone,blocked,new CancellationToken(true)); throw new Exception("Cancellation was swallowed."); }
            catch(OperationCanceledException) { }
            File.WriteAllText(Path.Combine(root,"mods","matched.jar"),"CHANGED");
            try { Resolve(standalone,blocked); throw new Exception("Changed JAR was accepted."); }
            catch(IOException) { }
            Check(blocked.Calls==0 && original.SequenceEqual(Json.Encode(standalone)),"cancelled or stale review never submits hashes");
            Console.WriteLine("Automatic distribution checks passed: "+checks);
        }
    }
}
