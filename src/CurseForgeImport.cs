using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace ModLink
{
    // First install only. The launcher resolves exact project/file pairs under its
    // own distribution rules. No mod binaries, download URLs or overrides enter this ZIP.
    public static class CurseForgeImport
    {
        static bool Version(string value) =>
            Regex.IsMatch(value??"",@"\A[a-zA-Z0-9][a-zA-Z0-9+._-]{0,79}\z") && !value.Contains("..");

        public static int Count(Manifest m) =>
            (m.Loader=="forge" || m.Loader=="fabric" || m.Loader=="neoforge") &&
            Version(m.Minecraft) && Version(m.LoaderVersion)
                ? m.Files.Count(f=>f.CurseForge!=null) : 0;

        public static byte[] Create(Manifest m)
        {
            Policy.Validate(m);
            if(Count(m)==0) throw new InvalidDataException("This pack has no compatible CurseForge import references.");
            var refs=m.Files.Where(f=>f.CurseForge!=null).Select(f=>f.CurseForge).OrderBy(f=>f.Project).ToList();
            if(refs.GroupBy(r=>r.Project).Any(g=>g.Count()>1) || refs.GroupBy(r=>r.File).Any(g=>g.Count()>1))
                throw new InvalidDataException("A project or file appears twice. Review the selected versions before importing.");
            var spec=new {
                minecraft=new { version=m.Minecraft, modLoaders=new[]{new { id=m.Loader+"-"+m.LoaderVersion,primary=true }} },
                manifestType="minecraftModpack",manifestVersion=1,
                name=m.PackId,version=m.Version.ToString(System.Globalization.CultureInfo.InvariantCulture),author=m.Publisher,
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

        public static void Save(Manifest m,string destination)
        {
            if(!string.Equals(Path.GetExtension(destination),".zip",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Choose a new ZIP file.");
            Policy.RejectLinks(destination);
            byte[] data=Create(m);
            using var output=new FileStream(destination,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            output.Write(data,0,data.Length);
        }
    }
}
