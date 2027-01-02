using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace ModLink
{
    // The launcher resolves exact project/file pairs under its
    // own distribution rules. No mod binaries, download URLs or overrides enter this ZIP.
    public static class CurseForgeImport
    {
        static bool Version(string value) =>
            Regex.IsMatch(value??"",@"\A[a-zA-Z0-9][a-zA-Z0-9+._-]{0,79}\z") && !value.Contains("..");

        public static int Count(Manifest m) =>
            (m.Loader=="forge" || m.Loader=="fabric" || m.Loader=="neoforge") &&
            Version(m.Minecraft) && Version(m.LoaderVersion)
                ? m.Files.Count(f=>f.CurseForge!=null) : 0;

        // SyncPlan.Downloads may omit the import references. Always take IDs
        // from the verified release, matching only unsupplied manual entries.
        internal static IEnumerable<PackFile> Missing(Manifest m,IEnumerable<PackFile> missing)
        {
            var needed=new HashSet<(string,string)>(missing.Where(f=>f.Source=="manual")
                .Select(f=>(f.Path,f.Sha256)));
            return m.Files.Where(f=>f.Source=="manual" && f.CurseForge!=null && needed.Contains((f.Path,f.Sha256)));
        }

        public static int CountMissing(Manifest m,IEnumerable<PackFile> missing) =>
            Count(m)==0 ? 0 : Missing(m,missing).Count();

        public static byte[] Create(Manifest m) => Build(m,null);

        public static byte[] CreateMissing(Manifest m,IEnumerable<PackFile> missing) =>
            Build(m,missing??throw new ArgumentNullException(nameof(missing)));

        internal static byte[] Build(Manifest m,IEnumerable<PackFile> missing,string temporaryName=null)
        {
            Policy.Validate(m);
            if(Count(m)==0) throw new InvalidDataException("This pack has no compatible CurseForge import references.");
            var files=missing==null ? m.Files.Where(f=>f.CurseForge!=null) : Missing(m,missing);
            var refs=files.Select(f=>f.CurseForge).OrderBy(f=>f.Project).ToList();
            if(refs.Count==0)throw new InvalidDataException("No missing mods have a CurseForge import reference.");
            if(refs.GroupBy(r=>r.Project).Any(g=>g.Count()>1) || refs.GroupBy(r=>r.File).Any(g=>g.Count()>1))
                throw new InvalidDataException("A project or file appears twice. Review the selected versions before importing.");
            var spec=new {
                minecraft=new { version=m.Minecraft, modLoaders=new[]{new { id=m.Loader+"-"+m.LoaderVersion,primary=true }} },
                manifestType="minecraftModpack",manifestVersion=1,
                name=temporaryName ?? (missing==null ? m.PackId : m.PackId+"-missing-mods"),version=m.Version.ToString(System.Globalization.CultureInfo.InvariantCulture),author=m.Publisher,
                files=refs.Select(r=>new { projectID=r.Project,fileID=r.File,required=true }).ToArray(),
                overrides="overrides"
            };
            var bytes=Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(spec));
            using var output=new MemoryStream();
            using(var zip=new ZipArchive(output,ZipArchiveMode.Create,true))
            {
                zip.CreateEntry("overrides/");
                using var metadata=zip.CreateEntry("manifest.json").Open();
                metadata.Write(bytes,0,bytes.Length);
            }
            return output.ToArray();
        }

        public static void Save(Manifest m,string destination) => Write(destination,Create(m));

        public static void SaveMissing(Manifest m,string destination,IEnumerable<PackFile> missing) =>
            Write(destination,CreateMissing(m,missing));

        static void Write(string destination,byte[] data)
        {
            if(!string.Equals(Path.GetExtension(destination),".zip",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Choose a new ZIP file.");
            Policy.RejectLinks(destination);
            using var output=new FileStream(destination,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            output.Write(data,0,data.Length);
        }
    }
}
