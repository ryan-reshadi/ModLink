using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace ModLink
{
    internal static class ProfileTests
    {
        static int checks;
        static void Check(bool correct, string description)
        {
            if (!correct) throw new Exception("Profile test failed: " + description);
            checks++;
        }

        static void Reject<T>(Action action, string description) where T : Exception
        {
            try { action(); }
            catch (T) { checks++; return; }
            throw new Exception("Profile test expected " + typeof(T).Name + ": " + description);
        }

        static string Put(string root, string relative, string contents)
        {
            string path = Path.Combine(root, relative.Replace('/', '\\'));
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, contents);
            return path;
        }

        static string Sha(string file, bool longHash = false)
        {
            using HashAlgorithm algo = longHash ? SHA512.Create() : SHA1.Create();
            return Files.Hex(algo.ComputeHash(File.ReadAllBytes(file)));
        }

        public static void Run(string root)
        {
            checks = 0;
            string folder = Directory.CreateDirectory(Path.Combine(root, "CurseForge", "Instances", "Synthetic")).FullName;
            var mod = Put(folder, "mods/sample.jar", "synthetic mod");
            string meta = "{\"gameVersion\":\"1.20.1\",\"isUnlocked\":true,\"name\":\"Demo\",\"guid\":\"demo-1\","
                + "\"baseModLoader\":{\"name\":\"forge-47.4.0\"},\"installedAddons\":[{\"allowModDistribution\":false,"
                + "\"webSiteURL\":\"https://www.curseforge.com/minecraft/mc-mods/my-demo\","
                + "\"installedFile\":{\"id\":123,\"downloadUrl\":\"https://example.invalid/blocked\","
                + "\"hashes\":[{\"value\":\"" + Sha(mod) + "\"}]}}]}";
            Put(folder, "minecraftinstance.json", meta);
            Put(folder, "config/main.toml", "sample");
            Put(folder, "kubejs/startup_scripts/items.js", "sample");
            foreach (var local in new[] { "options.txt", "mods/sample2.jar.disabled", "mods/.connector/private.jar",
                "config/craftedcore/cache/player_profiles/u.json", "kubejs/probe/test.js", "saves/test/stats/u.json",
                "config/voicechat/profile.json", "config/forge-client.toml" })
                Put(folder, local, "personal");
            var all = Profiles.Discover(Path.GetDirectoryName(Path.GetDirectoryName(folder)));
            Check(all.Count == 1 && !all[0].Locked && all[0].Name == "Demo", "launcher data root");
            var cf = Profiles.Inspect(folder);
            Check(cf.Root == folder && cf.Launcher == "CurseForge" && cf.Loader == "forge"
                && cf.LoaderVersion == "47.4.0" && cf.Minecraft == "1.20.1", "CurseForge loader");
            var scan = Profiles.Inventory(cf);
            Check(scan.Count == 3 && scan[0].Path == "mods/sample.jar" && scan.Count(f => f.Suggested) == 1,
                "only active mods and allowed content with opt-in configs");
            Check(scan[0].Url == "https://www.curseforge.com/minecraft/mc-mods/my-demo/files/123", "manual official page only");
            Check(scan[0].CurseForge==null,"incomplete project metadata never produces a launcher reference");
            var exact=meta.Replace("\"allowModDistribution\":false", "\"allowModDistribution\":false,\"addonID\":42,\"categoryClassID\":6,\"gameID\":432,\"isEnabled\":true,\"exportDisabledReason\":0")
                .Replace("\"id\":123", "\"id\":123,\"projectId\":42,\"isAvailable\":true,\"restrictProjectFileAccess\":0");
            Put(folder, "minecraftinstance.json",exact);
            var rows=Publisher.Restore(Profiles.Inventory(cf),null);
            Manifest Make()=>Publisher.Prepare(cf,"demo-pack","Demo","Author",1,"",rows,CancellationToken.None);
            var pack=Signing.Verify(Signing.Sign(root,Make())).Manifest;
            Check(CurseForgeImport.Count(pack)==1 && pack.Files[0].Source=="manual","signed import reference, no mirroring");
            using(var zip=new ZipArchive(new MemoryStream(CurseForgeImport.Create(pack)),ZipArchiveMode.Read))
            {
                Check(zip.Entries.Count==2 && zip.GetEntry("overrides/").Length==0,"empty overrides and manifest only");
                using var reader=new StreamReader(zip.GetEntry("manifest.json").Open());
                string serialized=reader.ReadToEnd();
                dynamic manifest=new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(serialized);
                Check(manifest["minecraft"]["modLoaders"][0]["id"]=="forge-47.4.0" && manifest["files"][0]["fileID"]==123
                    && manifest["files"][0]["projectID"]==42 && manifest["files"][0]["required"]==true, "import pins exact IDs and loader");
                Check(!serialized.Contains("http") && !serialized.Contains(".jar") && !serialized.Contains("guid") && !serialized.Contains("sample"), "no private or direct sources");
            }
            var target=Path.Combine(root,"import.zip");
            CurseForgeImport.Save(pack,target);
            Reject<IOException>(()=>CurseForgeImport.Save(pack,target),"preserve existing ZIP");
            MissingModsTest(root,pack);
            pack.Files[0].CurseForge.File++;
            Reject<InvalidDataException>(()=>CurseForgeImport.Create(pack),"mismatched source ID");
            Put(folder, "minecraftinstance.json",exact.Replace("\"exportDisabledReason\":0","\"exportDisabledReason\":1"));
            Check(Profiles.Inventory(cf)[0].CurseForge==null,"honor export restrictions");
            Put(folder, "minecraftinstance.json",exact.Replace("\"projectId\":42","\"projectId\":44"));
            Check(Profiles.Inventory(cf)[0].CurseForge==null,"stale project ID blocked");
            Put(folder, "mods/sample.jar", "SYNTHETIC MOD");
            Reject<IOException>(()=>Make(),"same-length changes invalidate scanned source");
            Put(folder, "mods/sample.jar", "modified locally");
            Check(Profiles.Inventory(cf)[0].Url == "", "ignore stale metadata");
            Put(folder, "minecraftinstance.json", meta.Replace("true", "false"));
            Check(Profiles.Inspect(folder).Locked, "managed CurseForge");
            Reject<InvalidOperationException>(() => Profiles.Inventory(cf), "lock changed after scan");
            Reject<InvalidDataException>(() => Profiles.Custom(folder), "cannot override a CurseForge lock");

            string roaming = Path.Combine(root, "AppData");
            string prism = Path.Combine(roaming, "PrismLauncher", "instances", "Test 2");
            string game = Path.Combine(prism, ".minecraft");
            Put(prism, "instance.cfg", "[General]\nname=My Test\nManagedPack=false");
            Put(prism, "mmc-pack.json", "{\"components\":[{\"uid\":\"net.minecraft\",\"version\":\"1.21\"},"
                + "{\"uid\":\"net.fabricmc.fabric-loader\",\"version\":\"0.16.0\"}]}");
            string hash = Sha(Put(game, "mods/new.jar", "fake jar"));
            const string cdn = "https://cdn.modrinth.com/data/example/versions/demo/new.jar";
            Put(game, "mods/.index/new.pw.toml", "filename = \"new.jar\"\n[download]\nhash = \"" + hash + "\"\nurl = \"" + cdn + "\"");
            var pp = Profiles.Inspect(game);
            Check(pp.Root == game && pp.Name == "My Test" && pp.Loader == "fabric" && pp.LoaderVersion == "0.16.0"
                && pp.Launcher == "Prism", "Prism child directory");
            Check(Profiles.Inspect(prism).Root == game, "Prism instance root");
            Check(Profiles.Inventory(pp).Single().Url == cdn, "Prism hash reference");
            Check(Profiles.LaunchArguments(pp, roaming) == "--launch \"Test 2\"", "Prism uses local ID");
            Check(Profiles.LaunchArguments(pp, root) == "", "nondefault Prism home gets no ID");
            Put(prism, "instance.cfg", "ManagedPack=true");
            Check(Profiles.Inspect(prism).Locked, "Prism managed pack");
            Reject<InvalidDataException>(() => Profiles.Custom(game), "Prism child cannot bypass lock");
            Directory.CreateDirectory(Path.Combine(prism, "minecraft"));
            Check(Profiles.Inspect(prism).Root == Path.Combine(prism, "minecraft"), "Prism prefers minecraft directory");

            string old = Path.Combine(root, "legacy");
            Put(old, "profile.json", "{\"metadata\":{\"name\":\"Legacy\",\"game_version\":\"1.20.1\","
                + "\"loader\":\"forge\",\"loader_version\":{\"id\":\"47.4.0\"},\"linked_data\":{\"project_id\":\"x\"}}}");
            Check(Profiles.Inspect(old).Locked && Profiles.Inspect(old).LoaderVersion == "47.4.0", "legacy Modrinth");
            string custom = Directory.CreateDirectory(Path.Combine(root, "other")).FullName;
            Check(Profiles.Inspect(custom) == null && Profiles.Custom(custom).Launcher == "Custom", "empty custom");
            Put(custom, "personal.txt", "unrelated");
            Reject<InvalidDataException>(() => Profiles.Custom(custom), "unrelated nonempty folder");
            Reject<IOException>(() => Profiles.Custom("relative"), "relative path");
            DatabaseTest(root);
            ResolverTest(root);
            Console.WriteLine("Profile and Modrinth checks passed: " + checks);
        }

        static void MissingModsTest(string root,Manifest original)
        {
            var pack=Json.Decode<Manifest>(Json.Encode(original));
            var sample=pack.Files.Single();
            pack.Files.Add(new PackFile { Path="mods/available.jar", Source="manual", Sha256=Files.Key("available"), Size=9,
                Url="https://www.curseforge.com/minecraft/mc-mods/available/files/456",
                CurseForge=new CurseReference{Project=43,File=456} });
            pack.Files.Add(new PackFile { Path="mods/automatic.jar", Source="modrinth", Sha256=Files.Key("auto"), Size=4,
                Url="https://cdn.modrinth.com/data/automatic/versions/v/automatic.jar",
                CurseForge=new CurseReference{Project=44,File=789} });
            pack.Files.Add(new PackFile { Path="mods/manual.jar", Source="manual", Sha256=Files.Key("manual"), Size=6 });
            pack.Files.Add(new PackFile { Path="mods/local.jar", Source="asset", Sha256=Files.Key("local"), Size=5 });
            var release=Signing.Verify(Signing.Sign(root,pack));
            string profileRoot=Directory.CreateDirectory(Path.Combine(root,"existing")).FullName;
            var profile=new Profile{Root=profileRoot,Loader=pack.Loader,LoaderVersion=pack.LoaderVersion,Minecraft=pack.Minecraft};
            Put(profileRoot,"mods/available.jar","available");
            var downloads=Sync.Preview(root,profile,release).Downloads;
            Check(CurseForgeImport.Count(release.Manifest)==3 && CurseForgeImport.CountMissing(release.Manifest,downloads)==1,
                "helper excludes present mods, automatic sources and mods without import IDs");
            var needed=downloads.Single(f=>f.Path==sample.Path);
            needed.CurseForge=new CurseReference{Project=999,File=999};
            var filename=Path.Combine(root,"missing.zip");
            CurseForgeImport.SaveMissing(release.Manifest,filename,downloads);
            using(var zip=ZipFile.OpenRead(filename))
            {
                using var reader=new StreamReader(zip.GetEntry("manifest.json").Open());
                string json=reader.ReadToEnd();
                dynamic spec=new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(json);
                Check(zip.Entries.Count==2 && zip.GetEntry("overrides/").Length==0 &&
                    spec["name"]==pack.PackId+"-missing-mods" && ((System.Collections.ICollection)spec["files"]).Count==1 &&
                    spec["files"][0]["projectID"]==42 && spec["files"][0]["fileID"]==123 &&
                    !json.Contains("http") && !json.Contains(".jar"),"helper uses only signed IDs and a distinct profile name");
            }
            Reject<IOException>(()=>CurseForgeImport.SaveMissing(release.Manifest,filename,downloads),"helper never replaces an existing ZIP");
            var remaining=downloads.Where(f=>f.Path!=sample.Path);
            Reject<InvalidDataException>(()=>CurseForgeImport.CreateMissing(release.Manifest,remaining),"supplied files drop out of helper");
            needed.Sha256=Files.Key("stale");
            Check(CurseForgeImport.CountMissing(release.Manifest,downloads)==0,"helper ignores stale download hashes");
        }

        // Only for generating a synthetic database inside the test sandbox.
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern int sqlite3_open16(string name, out IntPtr db);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern int sqlite3_exec(IntPtr db, byte[] sql, IntPtr callback, IntPtr arg, IntPtr error);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern int sqlite3_close(IntPtr db);

        static void DatabaseTest(string root)
        {
            string home = Path.Combine(root, "Modrinth App");
            var path = Directory.CreateDirectory(Path.Combine(home, "profiles", "Test")).FullName;
            var shared = Directory.CreateDirectory(Path.Combine(home, "profiles", "Shared")).FullName;
            string file = Path.Combine(home, "app.db");
            Check(sqlite3_open16(file, out IntPtr db) == 0, "create SQLite fixture");
            try
            {
                string sql = @"CREATE TABLE instances (id, path, name, applied_content_set_id);
                    CREATE TABLE instance_content_sets (id, game_version, loader, loader_version);
                    CREATE TABLE instance_links (instance_id, link_kind);
                    INSERT INTO instances VALUES ('1','Test','Example','3'),('2','Shared','Second','3');
                    INSERT INTO instance_content_sets VALUES ('3','1.21.1','neoforge','21.1.142');
                    INSERT INTO instance_links VALUES ('2','shared_instance');";
                Check(sqlite3_exec(db, Encoding.UTF8.GetBytes(sql + "\0"), IntPtr.Zero, IntPtr.Zero, IntPtr.Zero) == 0,
                    "seed synthetic SQLite");
            }
            finally { sqlite3_close(db); }
            var hash = Files.Hash(file);
            var profile = Profiles.Inspect(path);
            Check(profile.Launcher == "Modrinth" && profile.Loader == "neoforge" && profile.Name == "Example" &&
                profile.Minecraft == "1.21.1" && profile.LoaderVersion == "21.1.142" && !profile.Locked, "current Modrinth database");
            Check(Profiles.Inspect(shared).Locked && Profiles.Discover(home).Count == 2, "Modrinth shared lock");
            Check(Profiles.Discover(shared).Single().Locked, "direct Modrinth instance selection");
            Reject<InvalidDataException>(() => Profiles.Custom(shared), "Modrinth lock cannot be overridden");
            Check(Profiles.Inventory(profile).Count == 0, "optional cache may be missing");
            Check(Files.Hash(file) == hash && Directory.GetFiles(home).Length == 1, "read-only SQLite without side files");
            Put(home, "app.db-wal", "synthetic journal");
            Reject<IOException>(() => Profiles.Inspect(path), "active database");
            string old = Path.Combine(root, "Old Modrinth App");
            string legacy = Directory.CreateDirectory(Path.Combine(old, "profiles", "Test")).FullName;
            string linked = Directory.CreateDirectory(Path.Combine(old, "profiles", "Linked")).FullName;
            Check(sqlite3_open16(Path.Combine(old, "app.db"), out db) == 0, "create prior SQLite fixture");
            try
            {
                string sql = @"CREATE TABLE profiles (path,name,game_version,mod_loader,mod_loader_version,locked,linked_project_id);
                    INSERT INTO profiles VALUES ('Test','My Profile','1.20.1','forge','47.4.0',NULL,NULL),
                        ('Linked','Upstream','1.20.1','forge','47.4.0',1,'example');";
                Check(sqlite3_exec(db, Encoding.UTF8.GetBytes(sql + "\0"), IntPtr.Zero, IntPtr.Zero, IntPtr.Zero) == 0,
                    "seed prior SQLite");
            }
            finally { sqlite3_close(db); }
            Check(Profiles.Inspect(legacy).Loader == "forge" && !Profiles.Inspect(legacy).Locked, "prior SQLite profile");
            Check(Profiles.Inspect(linked).Locked, "prior SQLite managed lock");
        }

        sealed class Fake : HttpMessageHandler
        {
            public Func<string[], HttpResponseMessage> Reply;
            public int Calls;
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            {
                Calls++;
                Check(request.Method == HttpMethod.Post && request.RequestUri.AbsoluteUri == "https://api.modrinth.com/v2/version_files"
                    && request.Headers.UserAgent.Any() && request.Headers.Authorization == null, "public version lookup");
                var body = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(await request.Content.ReadAsStringAsync());
                var hashes = ((System.Collections.IEnumerable)body["hashes"]).Cast<string>().ToArray();
                Check((string)body["algorithm"] == "sha512" && body.Count == 2 &&
                    hashes.Length <= Modrinth.BatchSize && hashes.All(h => h.Length == 128 && h.All(Uri.IsHexDigit)), "send only bounded hashes");
                return Reply(hashes);
            }
        }

        static void ResolverTest(string root)
        {
            string folder = Path.Combine(root, "Resolve");
            var a = Sha(Put(folder, "mods/a.jar", "first"), true);
            var b = Sha(Put(folder, "mods/b.jar", "second"), true);
            Put(folder, "mods/c.jar", "second");
            var p = Profiles.Custom(folder);
            var mods = Profiles.Inventory(p);
            const string cdn = "https://cdn.modrinth.com/data/p/versions/v/test.jar";
            string variant(string hash, string url) => "{\"hashes\":{\"sha512\":\""+hash+"\"},\"url\":\""+url+"\"}";
            var text = "{\""+a+"\":{\"files\":["+variant(b,cdn)+","+variant(a,"https://evil.invalid/data/mod.jar")
                +"]},\""+b+"\":{\"files\":["+variant(a,cdn+"-bad")+","+variant(b,cdn)+"]}}";
            var fake = new Fake { Reply = hashes => {
                Check(hashes.Length == 2 && hashes.Contains(a) && hashes.Contains(b), "deduplicated by hash");
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(text) };
            } };
            var results = Modrinth.ResolveAsync(p, mods, CancellationToken.None, fake).GetAwaiter().GetResult();
            Check(results.Count == 2 && results["mods/b.jar"] == cdn && results["mods/c.jar"] == cdn, "verified exact CDN variants");
            var unused = new Fake();
            Reject<InvalidDataException>(() => Modrinth.ResolveAsync(p,
                new List<Candidate> { new Candidate { Path = "config/private.json" } }, CancellationToken.None, unused).GetAwaiter().GetResult(),
                "no config uploads");
            Check(unused.Calls == 0, "no requests for invalid files");
            var tooBig = new Fake { Reply = hashes => new HttpResponseMessage(HttpStatusCode.OK) {
                Content = new ByteArrayContent(new byte[Modrinth.ResponseLimit + 1]) } };
            Reject<HttpRequestException>(() => Modrinth.ResolveAsync(p, mods, CancellationToken.None, tooBig).GetAwaiter().GetResult(),
                "response size enforced");
            for (int i = 0; i < Modrinth.BatchSize; i++) Put(folder, "mods/extra" + i + ".jar", "new" + i);
            var batches = new Fake { Reply = hashes => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") } };
            Modrinth.ResolveAsync(p, Profiles.Inventory(p), CancellationToken.None, batches).GetAwaiter().GetResult();
            Check(batches.Calls == 2, "batch split");
        }
    }
}
