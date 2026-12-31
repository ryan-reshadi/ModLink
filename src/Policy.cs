using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace ModLink
{
    // Shared by the scanner, publisher and updater. A signature cannot expand this policy.
    public static class Policy
    {
        public const int MaxManifest = 4194304;
        public const long MaxFile = 536870912L, MaxTotal = 4294967296L;
        public static readonly string[] Roots = { "mods", "config", "defaultconfigs", "kubejs", "resourcepacks", "shaderpacks", "datapacks", "tacz" };
        static readonly string[] ConfigExt = { ".json", ".json5", ".toml", ".properties", ".yml", ".yaml", ".cfg", ".conf", ".snbt", ".txt", ".xml" };
        static readonly string[] MediaExt = { ".json", ".mcmeta", ".mcfunction", ".nbt", ".snbt", ".png", ".ogg", ".lang", ".txt", ".fsh", ".vsh", ".glsl", ".obj", ".mtl", ".properties" };
        static readonly string[] LocalDirs = { "cache", "caches", "backup", "backups", "logs", "screenshots", "saves", "accounts", "voicechat", "xaero", "essential", "journeymap", "local", "player_profiles" };
        static readonly Regex Device = new Regex(@"^(?:con|prn|aux|nul|conin\$|conout\$|com[0-9¹²³]|lpt[0-9¹²³]) *(?:\.|$)", RegexOptions.CultureInvariant);
        static readonly Regex LocalConfig = new Regex(@"client|keybind|keymap|controls|account|password|token|credential|secret|server(s|list)?\.dat|options|fingerprint|embeddium|oculus|sodium|voicechat|xaero|\.bak\.", RegexOptions.CultureInvariant);

        public static bool Allowed(string relative)
        {
            if (string.IsNullOrEmpty(relative) || relative.Length > 210 || relative.IndexOf('\\') >= 0 ||
                !relative.IsNormalized(NormalizationForm.FormC) || relative.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format)) return false;
            var parts = relative.ToLowerInvariant().Split('/');
            if (parts.Length < 2 || !Roots.Contains(parts[0]) || parts.Any(p =>
                p.Length == 0 || p.Length > 150 || p[0] == '.' || p.Contains("~") || p.EndsWith(".",StringComparison.Ordinal) ||
                p != p.Trim() || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || Device.IsMatch(p) || LocalDirs.Contains(p))) return false;
            var leaf = parts.Last();
            var ext = Path.GetExtension(leaf);
            if (leaf == "options.txt" || leaf=="minecraftinstance.json" || leaf == "usercache.json" || leaf=="user-prefs.json") return false;
            switch (parts[0])
            {
                case "mods": return parts.Length == 2 && ext == ".jar";
                case "config":
                case "defaultconfigs": return ConfigExt.Contains(ext) && !LocalConfig.IsMatch(string.Join("/",parts.Skip(1)));
                case "kubejs":
                    if (parts.Length < 3) return false;
                    if (parts[1] == "client_scripts" || parts[1] == "server_scripts" || parts[1] == "startup_scripts") return ext == ".js";
                    if (parts[1] == "config") return ConfigExt.Contains(ext) && !LocalConfig.IsMatch(leaf) && !leaf.Contains("probe");
                    return (parts[1] == "assets" || parts[1] == "data") && MediaExt.Contains(ext);
                case "tacz":
                    if (parts[1]=="tacz_default_gun") return false;
                    if (ext==".lua") return parts.Length>=6 && (parts[2]=="assets" || parts[2]=="data") && parts[4]=="scripts";
                    goto default;
                default: return (parts.Length == 2 && ext == ".zip") || (parts.Length > 2 && MediaExt.Contains(ext));
            }
        }

        public static void CheckPath(string relative)
        {
            if (!Allowed(relative)) throw new InvalidDataException("Excluded or invalid pack path: " + relative);
        }

        public static void RejectLinks(string path)
        {
            for (string current = Path.GetFullPath(path); current != null; current = Path.GetDirectoryName(current))
            {
                try
                {
                    if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                        throw new InvalidDataException("Linked folders and files are not supported: " + current);
                }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }
            }
        }

        public static string Destination(string root, string relative)
        {
            CheckPath(relative);
            if (string.IsNullOrEmpty(root) || !Path.IsPathRooted(root) || root.StartsWith(@"\\"))
                throw new InvalidDataException("Choose a local game directory.");
            string dir = Path.GetFullPath(root).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            string result = Path.GetFullPath(Path.Combine(dir, relative.Replace('/', Path.DirectorySeparatorChar)));
            if (dir.Length < 4 || !result.StartsWith(dir, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Invalid instance path.");
            RejectLinks(result);
            return result;
        }

        public static bool ValidId(string id) => Regex.IsMatch(id ?? "", @"\A[a-z0-9][a-z0-9-]{2,63}\z");
        // Only https web links may be handed to the Windows shell. No user info or backslashes.
        public static bool ValidWebUrl(string url)
        {
            if (url == null || url.Length > 2048 || url.Any(char.IsControl) || url.Contains("\\") ||
                !Uri.TryCreate(url, UriKind.Absolute, out Uri u)) return false;
            return u.Scheme == "https" && u.IsDefaultPort && u.UserInfo.Length == 0;
        }
        public static bool ValidUrl(string source, string url)
        {
            if (source=="asset") return string.IsNullOrEmpty(url);
            if (source=="manual" && string.IsNullOrEmpty(url)) return true;
            if (url==null || url.Length>2048 || url.Any(char.IsControl) || url.Contains("\\") ||
                !Uri.TryCreate(url, UriKind.Absolute, out Uri u) || u.Scheme!="https" || !u.IsDefaultPort ||
                u.UserInfo.Length!=0 || u.Fragment.Length!=0 || u.Query.Length!=0) return false;
            if (source=="modrinth") return u.Host=="cdn.modrinth.com" && u.AbsolutePath.StartsWith("/data/", StringComparison.Ordinal);
            return source=="manual" && ((u.Host=="www.curseforge.com" && u.AbsolutePath.StartsWith("/minecraft/",StringComparison.Ordinal)) || u.Host=="modrinth.com");
        }

        public static void Validate(Manifest m)
        {
            if (m == null || (m.Format!=1 && m.Format!=2) || !ValidId(m.PackId) || m.Version < 1 ||
                new[] {m.Name, m.Publisher, m.Minecraft, m.Loader, m.LoaderVersion}.Any(s =>
                    string.IsNullOrWhiteSpace(s) || s.Length>100 || s.Any(char.IsControl) || s != s.Trim()) ||
                (m.Notes??"").Length > 2000 || m.Files==null || m.Files.Count==0 || m.Files.Count>8000)
                throw new InvalidDataException("Check the pack ID, name, publisher, versions and file selection.");
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long total = 0;
            foreach (var f in m.Files)
            {
                if (f==null) throw new InvalidDataException("Missing file details.");
                CheckPath(f.Path);
                if (f.CurseForge!=null && (f.CurseForge.Project<=0 || f.CurseForge.File<=0 ||
                    !f.Path.StartsWith("mods/",StringComparison.OrdinalIgnoreCase) || f.Source=="asset" ||
                    (f.Source=="manual" && (!Regex.IsMatch(f.Url??"", @"\Ahttps://www\.curseforge\.com/minecraft/mc-mods/[a-zA-Z0-9_-]+/files/[0-9]+\z") ||
                    !f.Url.EndsWith("/"+f.CurseForge.File.ToString(System.Globalization.CultureInfo.InvariantCulture),StringComparison.Ordinal)))))
                    throw new InvalidDataException("Invalid CurseForge reference for "+f.Path);
                if (!paths.Add(f.Path) || f.Size<0 || f.Size>MaxFile || (total += f.Size)>MaxTotal ||
                    !Regex.IsMatch(f.Sha256??"", @"\A[0-9a-f]{64}\z") || !ValidUrl(f.Source,f.Url))
                    throw new InvalidDataException("Duplicate path, unsafe source, invalid hash or size limit exceeded: " + f.Path);
            }
            foreach (var path in paths)
                for (int i=path.IndexOf('/'); i>=0; i=path.IndexOf('/',i+1))
                    if (paths.Contains(path.Substring(0,i))) throw new InvalidDataException("File and folder paths collide.");
            AssetBlocks.Validate(m);
        }
    }
}
