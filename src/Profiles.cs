using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace ModLink
{
    // Discovery is opt-in. The caller supplies a launcher directory or a specific profile.
    public static class Profiles
    {
        const string CurseFile = "minecraftinstance.json";
        const string PrismFile = "mmc-pack.json";
        const int MaxMetadataBytes = 32 * 1024 * 1024;
        static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        static bool IsLink(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

        static string Folder(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !Regex.IsMatch(path, @"^[a-zA-Z]:[\\/]"))
                throw new IOException("Select an existing local instance directory.");
            var dir = new DirectoryInfo(path);
            if (dir.Parent == null || !dir.Exists)
                throw new DirectoryNotFoundException("Select an existing instance folder, not a drive root.");
            for (var current = dir; current != null; current = current.Parent)
                if (IsLink(current.FullName)) throw new IOException("Use the actual instance directory, without links.");
            return dir.FullName.TrimEnd('\\', '/');
        }

        static bool Has(string folder, string file) => File.Exists(Path.Combine(folder, file));
        static bool IsPrism(string folder) => Has(folder, PrismFile) || Has(folder, "instance.cfg");

        static string Read(string file)
        {
            if (IsLink(file) || new FileInfo(file).Length > MaxMetadataBytes)
                throw new InvalidDataException("Unsafe or oversized profile metadata.");
            return File.ReadAllText(file);
        }

        static object Parse(string text) => new JavaScriptSerializer {
            MaxJsonLength = MaxMetadataBytes, RecursionLimit = 48
        }.DeserializeObject(text) ?? throw new InvalidDataException("Empty launcher metadata.");

        static object Value(object item, string key)
        {
            if (item is IDictionary<string, object> map && map.TryGetValue(key, out object value)) return value;
            return null;
        }

        static string Text(object item, string key) => Convert.ToString(Value(item, key), CultureInfo.InvariantCulture) ?? "";
        static object[] Items(object item, string key) => Value(item, key) as object[] ?? Array.Empty<object>();
        static bool Yes(string s) => Same(s, "true") || s == "1";
        static string Or(string text, string fallback) => string.IsNullOrWhiteSpace(text) ? fallback : text;

        static Profile New(string folder, string launcher)
        {
            var name = Path.GetFileName(folder);
            return new Profile {
                Name = name, InstanceId = name, Root = folder, Launcher = launcher,
                Minecraft = "", Loader = "", LoaderVersion = ""
            };
        }

        public static Profile Custom(string path)
        {
            var root = Folder(path);
            var parent = Path.GetDirectoryName(root);
            if (Has(root, CurseFile) || IsPrism(root) || IsPrism(parent) || Has(parent, CurseFile)
                || Has(root, "profile.json") || Has(root, "app.db") || ModDatabase(root) != null
                || Directory.Exists(Path.Combine(root, "instances")) || Directory.Exists(Path.Combine(root, "profiles")))
                throw new InvalidDataException("Choose the launcher’s game directory and inspect its metadata first.");
            if (Directory.EnumerateFileSystemEntries(root).Any()
                && !Policy.Roots.Any(d => Directory.Exists(Path.Combine(root, d))) && !Has(root, "options.txt"))
                throw new InvalidDataException("Choose an empty profile or a Minecraft game folder containing mods or config.");
            return New(root, "Custom");
        }

        public static List<Profile> Discover(string launcherRoot)
        {
            string root = Folder(launcherRoot);
            var direct = Inspect(root);
            if (direct != null) return new List<Profile> { direct };
            foreach (var child in new[] { "instances", "profiles" })
            {
                string nested = Path.Combine(root, child);
                if (Directory.Exists(nested) && !IsLink(nested) && !Has(nested, CurseFile) && !IsPrism(nested))
                { root = Folder(nested); break; }
            }
            var result = new List<Profile>();
            foreach (var dir in Directory.EnumerateDirectories(root))
            {
                try
                {
                    if (IsLink(dir)) continue;
                    var profile = Inspect(dir);
                    if (profile != null) result.Add(profile);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException ||
                    e is InvalidDataException || e is ArgumentException || e is InvalidOperationException)
                {
                    // A damaged sibling should not block discovery. Explicit selection will explain the error.
                }
            }
            return result.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        public static Profile Inspect(string path)
        {
            string root = Folder(path), name = Path.GetFileName(root), parent = Path.GetDirectoryName(root);
            if ((Same(name, "minecraft") || Same(name, ".minecraft")) && IsPrism(parent)) return Prism(parent);
            if (IsPrism(root)) return Prism(root);
            if (Has(root, CurseFile)) return Curse(root);
            string database = ModDatabase(root);
            if (database != null) return ModProfile(root, database);
            if (Has(root, "profile.json")) return LegacyModProfile(root);
            return null;
        }

        static string LoaderName(string loader)
        {
            string name = (loader ?? "").Trim().ToLowerInvariant();
            foreach (var kind in new[] { "forge", "fabric", "neoforge", "quilt", "vanilla" })
                if (name == kind || name.StartsWith(kind + "-", StringComparison.Ordinal)) return kind;
            return "";
        }

        static Profile Curse(string root)
        {
            var data = Parse(Read(Path.Combine(root, CurseFile)));
            var loader = Value(data, "baseModLoader");
            var p = New(root, "CurseForge");
            p.Name = Or(Text(data, "name"), p.Name);
            p.InstanceId = Or(Text(data, "guid"), p.InstanceId);
            p.Minecraft = Text(data, "gameVersion");
            string name = Text(loader, "name");
            p.Loader = LoaderName(name);
            if (p.Loader != "")
            {
                string version = name.Length > p.Loader.Length ? name.Substring(p.Loader.Length + 1) : "";
                version = Or(Text(loader, p.Loader + "Version"), version);
                string suffix = "-" + p.Minecraft;
                if (p.Minecraft != "" && version.EndsWith(suffix, StringComparison.Ordinal))
                    version = version.Substring(0, version.Length - suffix.Length);
                p.LoaderVersion = version;
            }
            bool managed = Value(data, "installedModpack") != null || long.TryParse(Text(data, "projectID"), out long project) && project > 0;
            p.Locked = !Yes(Text(data, "isUnlocked")) && (managed || Value(data, "isUnlocked") != null);
            if (p.Minecraft == "") throw new InvalidDataException("Missing CurseForge game version.");
            return p;
        }

        static Profile Prism(string root)
        {
            var data = Parse(Read(Path.Combine(root, PrismFile)));
            var p = New(root, "Prism");
            var game = Path.Combine(root, "minecraft");
            p.Root = Folder(Directory.Exists(game) ? game : Path.Combine(root, ".minecraft"));
            if (Has(root, "instance.cfg"))
                foreach (var line in Read(Path.Combine(root, "instance.cfg")).Split('\n'))
                {
                    int separator = line.IndexOf('=');
                    if (separator < 0) continue;
                    var key = line.Substring(0, separator).Trim();
                    var val = line.Substring(separator + 1).Trim();
                    if (Same(key, "name")) p.Name = Or(val, p.Name);
                    if (Same(key, "ManagedPack") && Yes(val)) p.Locked = true;
                }
            foreach (var component in Items(data, "components"))
            {
                string version = Or(Text(component, "version"), Text(component, "cachedVersion"));
                string loader;
                switch (Text(component, "uid"))
                {
                    case "net.minecraft": p.Minecraft = version; continue;
                    case "net.minecraftforge": loader = "forge"; break;
                    case "net.neoforged": case "net.neoforged.neoforge": loader = "neoforge"; break;
                    case "org.quiltmc.quilt-loader": loader = "quilt"; break;
                    case "net.fabricmc.fabric-loader": loader = "fabric"; break;
                    default: continue;
                }
                if (p.Loader != "" && p.Loader != loader) throw new InvalidDataException("Ambiguous Prism mod loader.");
                p.Loader = loader;
                p.LoaderVersion = version;
            }
            if (p.Minecraft == "") throw new InvalidDataException("Missing Prism game version.");
            return p;
        }

        static Profile LegacyModProfile(string root)
        {
            var data = Parse(Read(Path.Combine(root, "profile.json")));
            object meta = Value(data, "metadata") ?? data;
            var p = New(root, "Modrinth");
            p.Name = Or(Text(meta, "name"), p.Name);
            p.Minecraft = Text(meta, "game_version");
            p.Loader = LoaderName(Text(meta, "loader"));
            p.LoaderVersion = Or(Text(Value(meta, "loader_version"), "id"),
                Or(Text(meta, "loader_version"), Text(meta, "mod_loader_version")));
            p.Locked = Value(meta, "linked_data") != null || Yes(Text(meta, "locked")) ||
                Yes(Text(meta, "modpack_locked")) || Value(meta, "shared_instance_id") != null;
            if (p.Minecraft == "") throw new InvalidDataException("Unrecognized Modrinth profile metadata.");
            return p;
        }

        static string ModDatabase(string root)
        {
            var parent = Directory.GetParent(root);
            if (parent?.Parent == null || !Same(parent.Name, "profiles")) return null;
            string file = Path.Combine(parent.Parent.FullName, "app.db");
            return File.Exists(file) ? file : null;
        }

        static Profile ModProfile(string root, string database)
        {
            var p = New(root, "Modrinth");
            string[] row;
            using (var db = new Catalog(database))
            {
                // Only read the selected instance's identity, compatibility and lock state.
                if (db.Select("SELECT name FROM sqlite_master WHERE type='table' AND name='instances'").Any())
                {
                    row = db.Select(@"SELECT i.name,s.game_version,s.loader,s.loader_version,
                                coalesce(l.link_kind,'unmanaged'),i.id
                            FROM instances i JOIN instance_content_sets s ON s.id=i.applied_content_set_id
                            LEFT JOIN instance_links l ON l.instance_id=i.id
                            WHERE i.path=?1 LIMIT 1", p.InstanceId).FirstOrDefault();
                    if (row != null)
                    {
                        p.Locked = row[4] != "unmanaged";
                        p.InstanceId = row[5];
                        if (db.Select("SELECT name FROM sqlite_master WHERE type='table' AND name='instance_quarantines'").Any())
                            p.Locked |= db.Select("SELECT 1 FROM instance_quarantines WHERE instance_id=?1 LIMIT 1", p.InstanceId).Any();
                    }
                }
                else
                {
                    // Older Modrinth clients use profiles instead of content sets.
                    row = db.Select(@"SELECT name,game_version,mod_loader,mod_loader_version,locked,linked_project_id
                        FROM profiles WHERE path=?1 LIMIT 1", p.InstanceId).FirstOrDefault();
                    if (row != null) p.Locked = Yes(row[4]) || row[5] != "";
                }
            }
            if (row == null) throw new InvalidDataException("This folder has no matching Modrinth instance.");
            p.Name = Or(row[0], p.Name);
            p.Minecraft = row[1];
            p.Loader = LoaderName(row[2]);
            p.LoaderVersion = row[3];
            return p;
        }

        // Use Windows' built-in SQLite. Hold a read handle that excludes writers and skip
        // pending journals so immutable mode cannot return a stale view or create side files.
        sealed class Catalog : IDisposable
        {
            const string Library = "winsqlite3.dll";
            [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
            static extern int sqlite3_open_v2(byte[] uri, out IntPtr handle, int flags, IntPtr vfs);
            [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            [DllImport(Library, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode, ExactSpelling = true)]
            static extern int sqlite3_prepare16_v2(IntPtr db, string query, int len, out IntPtr statement, IntPtr tail);
            [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            [DllImport(Library, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode, ExactSpelling = true)]
            static extern int sqlite3_bind_text16(IntPtr statement, int index, string text, int length, IntPtr release);
            [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
            static extern int sqlite3_step(IntPtr statement);
            [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
            static extern int sqlite3_column_count(IntPtr statement);
            [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
            static extern IntPtr sqlite3_column_text16(IntPtr statement, int i);
            [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
            static extern int sqlite3_finalize(IntPtr statement);
            [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
            static extern int sqlite3_close(IntPtr db);

            readonly FileStream guard;
            IntPtr db;
            public Catalog(string path)
            {
                Policy.RejectLinks(path);
                try
                {
                    guard = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                    foreach (var suffix in new[] { "-wal", "-journal" })
                        if (File.Exists(path + suffix) && new FileInfo(path + suffix).Length > 0)
                            throw new IOException("Pending updates in Modrinth.");
                    var uri = Encoding.UTF8.GetBytes(new Uri(path).AbsoluteUri + "?mode=ro&immutable=1\0");
                    if (sqlite3_open_v2(uri, out db, 1 | 64, IntPtr.Zero) != 0)
                        throw new IOException("Unable to inspect Modrinth's database.");
                }
                catch (Exception ex)
                {
                    Dispose();
                    throw new IOException("Close Modrinth fully, then select this profile again.", ex);
                }
            }

            public IEnumerable<string[]> Select(string sql, string value = null)
            {
                if (sqlite3_prepare16_v2(db, sql, -1, out IntPtr stmt, IntPtr.Zero) != 0)
                    throw new InvalidDataException("Unrecognized Modrinth database schema.");
                try
                {
                    if (value != null && sqlite3_bind_text16(stmt, 1, value, -1, new IntPtr(-1)) != 0)
                        throw new InvalidDataException("Invalid Modrinth profile identity.");
                    int status;
                    while ((status = sqlite3_step(stmt)) == 100)
                    {
                        var fields = new string[sqlite3_column_count(stmt)];
                        for (int i = 0; i < fields.Length; i++)
                            fields[i] = Marshal.PtrToStringUni(sqlite3_column_text16(stmt, i)) ?? "";
                        yield return fields;
                    }
                    if (status != 101) throw new InvalidDataException("Cannot read Modrinth instance information.");
                }
                finally { sqlite3_finalize(stmt); }
            }

            public void Dispose()
            {
                if (db != IntPtr.Zero) { sqlite3_close(db); db = IntPtr.Zero; }
                guard?.Dispose();
            }
        }

        // URL hints are trusted only after their local launcher hash matches the file.
        // Publisher and updater independently verify the SHA-256 in the signed manifest.
        sealed class Sources
        {
            readonly Dictionary<string, string> urls = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            readonly Dictionary<string, CurseReference> imports = new Dictionary<string, CurseReference>(StringComparer.OrdinalIgnoreCase);
            readonly HashSet<int> widths = new HashSet<int>();

            void Add(string digest, string url)
            {
                if (string.IsNullOrEmpty(digest) || (digest.Length != 40 && digest.Length != 128)
                    || !digest.All(Uri.IsHexDigit)) return;
                if (!Policy.ValidUrl("modrinth", url) && (!Policy.ValidUrl("manual", url) || string.IsNullOrEmpty(url))) return;
                urls[digest] = url;
                widths.Add(digest.Length);
            }

            public void Resolve(string path, Candidate candidate)
            {
                foreach (var width in widths)
                {
                    using (HashAlgorithm hash = width == 40 ? SHA1.Create() : SHA512.Create())
                    using (var stream = File.OpenRead(path))
                    {
                        if (!urls.TryGetValue(Files.Hex(hash.ComputeHash(stream)), out var url)) continue;
                        stream.Position=0;
                        using var sha=SHA256.Create();
                        candidate.MatchedHash=Files.Hex(sha.ComputeHash(stream));
                        candidate.Url=url;
                        if(imports.TryGetValue(url,out var reference)) candidate.CurseForge=reference;
                        return;
                    }
                }
            }

            public void CurseForge(string root)
            {
                foreach (var mod in Items(Parse(Read(Path.Combine(root, CurseFile))), "installedAddons"))
                {
                    var file = Value(mod, "installedFile");
                    // Never rehost or turn launcher download URLs into public references.
                    string site = Text(mod, "webSiteURL").TrimEnd('/');
                    var match = Regex.Match(site, @"\Ahttps?://(?:www\.)?curseforge\.com/minecraft/(mc-mods/[a-zA-Z0-9_-]+)\z", RegexOptions.IgnoreCase);
                    if (!match.Success || !long.TryParse(Text(file, "id"), out long id) || id <= 0) continue;
                    var page = "https://www.curseforge.com/minecraft/" + match.Groups[1].Value + "/files/" + id;
                    foreach (var hash in Items(file, "hashes")) Add(Text(hash, "value"), page);
                    // The launcher can install a verified project/file pair itself. Omit stale,
                    // non-mod, disabled or export-restricted entries from the import ZIP.
                    if (id<=int.MaxValue && int.TryParse(Text(mod,"addonID"),out int project) && project>0
                        && int.TryParse(Text(file,"projectId"),out int source) && project==source
                        && Text(mod,"gameID")=="432" && Text(mod,"categoryClassID")=="6"
                        && Yes(Text(mod,"isEnabled")) && Yes(Text(file,"isAvailable"))
                        && !Yes(Text(mod,"isModified")) && !Yes(Text(mod,"isFuzzyMatch"))
                        && !Yes(Text(mod,"isWorkingCopy")) && !Yes(Text(file,"isEarlyAccessContent"))
                        && Text(mod,"exportDisabledReason")=="0" && Text(file,"restrictProjectFileAccess")=="0")
                        imports[page]=new CurseReference{Project=project,File=(int)id};
                }
            }

            public void ModrinthIndex(string root)
            {
                if (Has(root, "modrinth.index.json"))
                    foreach (var entry in Items(Parse(Read(Path.Combine(root, "modrinth.index.json"))), "files"))
                    {
                        var url = Items(entry, "downloads").OfType<string>().FirstOrDefault(u => Policy.ValidUrl("modrinth", u));
                        object hashes = Value(entry, "hashes");
                        Add(Or(Text(hashes, "sha1"), Text(hashes, "sha512")), url);
                    }
                if (Has(root, "profile.json") && Value(Parse(Read(Path.Combine(root, "profile.json"))), "projects")
                    is IDictionary<string, object> projects)
                    foreach (var project in projects.Values) ModrinthVersion(Value(Value(project, "metadata"), "version"));
            }

            void ModrinthVersion(object version)
            {
                foreach (var file in Items(version, "files"))
                    Add(Text(Value(file, "hashes"), "sha1"), Text(file, "url"));
            }

            public void ModrinthCache(Profile profile)
            {
                string path = ModDatabase(profile.Root);
                if (path == null) return;
                // Optional hint only. Older schemas and Windows versions without
                // SQLite JSON support may have no usable cached version URLs.
                using (var db = new Catalog(path))
                    foreach (var row in db.Select(@"SELECT DISTINCT json(c.data)
                        FROM instance_content_entries e JOIN cache c ON c.id=e.version_id
                        WHERE e.instance_id=?1 AND c.data_type IN ('version','version_v3')
                        AND length(c.data) < 524288 AND c.data IS NOT NULL LIMIT 4096", profile.InstanceId))
                    {
                        var data = Parse(row[0]);
                        ModrinthVersion(Value(data, "version") ?? data);
                    }
            }

            public void PrismIndex(string root)
            {
                string dir = Path.Combine(root, "mods", ".index");
                if (!Directory.Exists(dir)) return;
                Policy.RejectLinks(dir);
                // Only accept simple quoted hash/url pairs in a packwiz [download] table.
                foreach (var file in Directory.EnumerateFiles(dir, "*.pw.toml"))
                {
                    if (IsLink(file) || new FileInfo(file).Length > 262144) continue;
                    bool reading = false;
                    string url = "", hash = "";
                    foreach (var raw in Read(file).Split('\n'))
                    {
                        string line = raw.Trim();
                        if (line.StartsWith("[", StringComparison.Ordinal))
                        {
                            if (reading) break;
                            reading = line == "[download]";
                        }
                        if (!reading) continue;
                        var pair = line.Split(new[] { '=' }, 2);
                        if (pair.Length != 2) continue;
                        string key = pair[0].Trim(), val = pair[1].Trim().Trim('"', '\'');
                        if (key == "url") url = val;
                        if (key == "hash") hash = val;
                    }
                    if (Policy.ValidUrl("modrinth", url)) Add(hash, url);
                }
            }
        }

        public static List<Candidate> Inventory(Profile profile)
        {
            string root = Folder(profile.Root);
            if (profile.Locked || Inspect(root)?.Locked == true)
                throw new InvalidOperationException("This profile is managed by its launcher. Choose an editable profile.");
            var hints = new Sources();
            if (profile.Launcher == "CurseForge") hints.CurseForge(root);
            if (profile.Launcher == "Prism") hints.PrismIndex(root);
            if (profile.Launcher == "Modrinth")
            {
                hints.ModrinthIndex(root);
                try { hints.ModrinthCache(profile); }
                catch (InvalidDataException) { /* Missing optional launcher cache. */ }
                catch (ArgumentException) { /* Unsupported cached JSON. */ }
            }

            var files = new List<Candidate>();
            foreach (string area in Policy.Roots)
            {
                string start = Path.Combine(root, area);
                if (!Directory.Exists(start) || IsLink(start)) continue;
                var pending = new Stack<string>();
                pending.Push(start);
                while (pending.Count != 0)
                {
                    foreach (var path in Directory.EnumerateFileSystemEntries(pending.Pop()))
                    {
                        string relative = path.Substring(root.Length + 1).Replace('\\', '/');
                        if (relative.Length > 210 || Path.GetFileName(path).StartsWith(".", StringComparison.Ordinal) || IsLink(path)) continue;
                        bool mod = area == "mods";
                        if (Directory.Exists(path))
                        {
                            if (!mod && !Same(relative, "kubejs/probe") && !Same(relative, "tacz/tacz_default_gun") &&
                                !Same(Path.GetFileName(path), "cache")) pending.Push(path);
                            continue;
                        }
                        if (!Policy.Allowed(relative)) continue;
                        string checkedPath = Policy.Destination(root, relative);
                        long size = new FileInfo(checkedPath).Length;
                        if (size > Policy.MaxFile) throw new InvalidDataException("Oversized candidate: " + relative);
                        var candidate=new Candidate { Path = relative, Size = size, Suggested = mod, Url = "" };
                        if(mod) hints.Resolve(checkedPath,candidate);
                        files.Add(candidate);
                    }
                }
            }
            return files.OrderByDescending(f => f.Suggested).ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList();
        }

        // Never accept an executable or arguments from a pack. Custom Prism roots
        // may map the same instance ID to another game, so open the launcher only.
        internal static string LaunchArguments(Profile profile, string roaming)
        {
            if (profile.Launcher != "Prism") return "";
            var folder = Directory.GetParent(profile.Root);
            string defaults = Path.Combine(roaming, "PrismLauncher", "instances");
            if (!Same(folder?.Parent?.FullName, defaults) || !Same(folder.Name, profile.InstanceId) ||
                !Regex.IsMatch(profile.InstanceId, @"\A[\p{L}\p{N}_][\p{L}\p{N}_ .+()\-]{0,120}\z")) return "";
            return "--launch \"" + profile.InstanceId + "\"";
        }

        public static bool Launch(Profile profile)
        {
            var detected = Inspect(profile.Root);
            if (detected == null || detected.Launcher != profile.Launcher || detected.Locked) return false;
            string relative;
            switch (profile.Launcher)
            {
                case "Prism": relative = @"PrismLauncher\prismlauncher.exe"; break;
                case "CurseForge": relative = @"CurseForge Windows\CurseForge.exe"; break;
                case "Modrinth": relative = @"Modrinth App\Modrinth App.exe"; break;
                default: return false;
            }

            string file=InstalledApplication(relative);
            if(file==null)return false;
            using (var process = Process.Start(new ProcessStartInfo(file, LaunchArguments(detected, Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)))
                { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(file) }))
                return process != null;
        }

        internal static string InstalledApplication(string relative)
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            foreach (string baseDir in new[] { Path.Combine(local, "Programs"), local,
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) })
            {
                if (string.IsNullOrWhiteSpace(baseDir) || !Path.IsPathRooted(baseDir)) continue;
                string file = Path.Combine(baseDir, relative);
                if (!File.Exists(file)) continue;
                Policy.RejectLinks(file);
                return file;
            }
            return null;
        }
    }
}
