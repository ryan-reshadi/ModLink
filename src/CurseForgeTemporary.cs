using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32.SafeHandles;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace ModLink
{
    // A one-shot receipt for a single launcher submission. An existing profile,
    // a name found by discovery, or a suffixed copy can never earn a receipt.
    internal sealed class CurseForgeTemporary
    {
        internal string Name { get; }="ModLink-"+Guid.NewGuid().ToString("N");
        readonly string original,parent,author,version,minecraft,loader;
        readonly DateTime reserved=DateTime.UtcNow.AddSeconds(-2);
        readonly Dictionary<int,(int Id,string Name,string Hash,long Size)> files=new();
        int attempted;

        static void Require(bool condition)
        {
            if(!condition)throw new InvalidDataException("The temporary CurseForge profile could not be verified.");
        }

        static void RequireAbsent(string path)
        {
            Policy.RejectLinks(path);
            try { File.GetAttributes(path); }
            catch(FileNotFoundException) { return; }
            throw new IOException("The temporary profile name is already in use.");
        }

        internal static CurseForgeTemporary Reserve(Profile target,Manifest m,List<PackFile> needed)
        {
            Policy.Validate(m);
            Require(target.Launcher=="CurseForge" && !target.Locked &&
                Regex.IsMatch(target.Root??"", @"\A[a-zA-Z]:[\\/]") && CurseForgeImport.Count(m)>0);
            return new CurseForgeTemporary(target,m,needed);
        }

        CurseForgeTemporary(Profile target,Manifest m,List<PackFile> needed)
        {
            var root=new DirectoryInfo(target.Root);
            var instances=root.Parent;
            Require(instances?.Parent!=null && instances.Name.Equals("Instances",StringComparison.OrdinalIgnoreCase));
            string marker=Path.Combine(root.FullName,"minecraftinstance.json");
            Policy.RejectLinks(marker);
            Require(File.Exists(marker));
            parent=instances.Parent.FullName;
            original=Path.Combine(instances.FullName,Name);
            RequireAbsent(original);
            author=m.Publisher;
            version=m.Version.ToString(CultureInfo.InvariantCulture);
            minecraft=m.Minecraft;
            loader=m.Loader+"-"+m.LoaderVersion;
            foreach(var f in CurseForgeImport.Missing(m,needed))
                files.Add(f.CurseForge.Project,(f.CurseForge.File,Path.GetFileName(f.Path),f.Sha256,f.Size));
            Require(files.Count>0 && files.Count==needed.Count &&
                files.Values.Select(f=>f.Id).Distinct().Count()==files.Count &&
                files.Values.Select(f=>f.Hash).Distinct().Count()==files.Count);
        }

        // Missing, mistyped or unexpected identity fields fail closed. In an
        // unlinked profile the launcher can still default PreferenceAutoSync to true.
        void CheckMetadata(byte[] json,string marker)
        {
            var parser=new JavaScriptSerializer{MaxJsonLength=32*1024*1024,RecursionLimit=48};
            var meta=(Map)parser.DeserializeObject(new UTF8Encoding(false,true).GetString(json).TrimStart('\uFEFF'));
            Require(Guid.TryParseExact(marker,"D",out var guid) && guid!=Guid.Empty && (string)meta["guid"]==marker &&
                (string)meta["name"]==Name && original.Equals(((string)meta["installPath"]).TrimEnd('\\','/'),StringComparison.OrdinalIgnoreCase) &&
                meta["gameTypeID"] is 432 && (string)meta["gameVersion"]==minecraft &&
                (string)((Map)meta["baseModLoader"])["name"]==loader && meta["isUnlocked"] is true &&
                meta["isValid"] is true && meta["isEnabled"] is true && meta["isVanilla"] is false);
            Require(meta["playedCount"] is 0 && meta["timePlayed"] is 0 && (string)meta["lastPlayed"]=="0001-01-01T00:00:00" &&
                DateTimeOffset.TryParse((string)meta["installDate"],CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out var installed) &&
                installed.UtcDateTime>=reserved && installed.UtcDateTime<=DateTime.UtcNow.AddSeconds(2));
            Require(meta["projectID"] is 0 && meta["fileID"] is 0 && meta["installedModpack"]==null &&
                meta["wasNameManuallyChanged"] is false && meta["wasGameVersionTypeIdManuallyChanged"] is false &&
                meta["isMemoryOverride"] is false && meta["javaArgsOverride"]==null && meta["customAuthor"]==null &&
                meta["groupId"]==null && meta["profileImagePath"]==null && meta["preferenceModdingFolderPath"]==null &&
                ((object[])meta["modpackOverrides"]).Length==0);
            var sync=(Map)meta["syncProfile"];
            Require(sync["PreferenceEnabled"] is false && sync["SyncProfileID"] is 0 && sync["SavedVariablesProfile"]==null);
            var spec=(Map)meta["manifest"];
            var game=(Map)spec["minecraft"];
            var modLoader=(Map)((object[])game["modLoaders"]).Single();
            Require((string)spec["name"]==Name && (string)spec["author"]==author && (string)spec["version"]==version &&
                (string)spec["manifestType"]=="minecraftModpack" && spec["manifestVersion"] is 1 &&
                (string)spec["overrides"]=="overrides" && (string)game["version"]==minecraft &&
                (string)modLoader["id"]==loader && modLoader["primary"] is true &&
                (!spec.ContainsKey("description") || spec["description"]==null) &&
                (!spec.ContainsKey("projectID") || spec["projectID"]==null));
            var refs=((object[])spec["files"]).Cast<Map>().ToDictionary(f=>(int)f["projectID"]);
            var addons=((object[])meta["installedAddons"]).Cast<Map>().ToDictionary(f=>(int)f["addonID"]);
            Require(refs.Count==files.Count && addons.Count==files.Count);
            foreach(var pair in files)
            {
                var reference=refs[pair.Key];
                var addon=addons[pair.Key];
                var file=(Map)addon["installedFile"];
                Require(reference["required"] is true && (int)reference["fileID"]==pair.Value.Id &&
                    (!reference.ContainsKey("isLocked") || reference["isLocked"] is false) &&
                    addon["isEnabled"] is true && (int)file["projectId"]==pair.Key &&
                    (int)file["id"]==pair.Value.Id && (string)file["fileName"]==pair.Value.Name);
            }
        }

        // Mark the exact handles we hashed for deletion. A replacement at the
        // same path must never be deleted, even during a concurrent launcher edit.
        [StructLayout(LayoutKind.Sequential)]
        struct FileInfoNative
        {
            public FileAttributes Attributes;
            public System.Runtime.InteropServices.ComTypes.FILETIME Created,Accessed,Written;
            public uint Volume,SizeHigh,SizeLow,Links,IndexHigh,IndexLow;
        }
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
        static extern SafeFileHandle CreateFile(string path,uint access,uint share,IntPtr security,uint mode,uint flags,IntPtr template);
        [DllImport("kernel32.dll")]
        static extern bool GetFileInformationByHandle(SafeFileHandle handle,out FileInfoNative info);
        [DllImport("kernel32.dll")]
        static extern bool SetFileInformationByHandle(SafeFileHandle handle,int type,ref byte data,uint length);

        static FileStream Open(string path,List<FileStream> held,bool cache=false)
        {
            Policy.RejectLinks(path);
            const uint read=0x80000000,delete=0x10000,openExisting=3,openReparsePoint=0x200000;
            var h=CreateFile(path,cache?read:read|delete,cache?1u:0u,IntPtr.Zero,openExisting,openReparsePoint,IntPtr.Zero);
            try
            {
                Require(!h.IsInvalid && GetFileInformationByHandle(h,out var info) && info.Links==1 &&
                    (info.Attributes & (FileAttributes.ReparsePoint|FileAttributes.Directory))==0 &&
                    (cache || (info.Attributes & (FileAttributes.ReadOnly|FileAttributes.System))==0));
                var stream=new FileStream(h,FileAccess.Read);
                held.Add(stream);
                return stream;
            }
            catch { h.Dispose(); throw; }
        }

        static void CheckJar(FileStream stream,string hash,long size)
        {
            using var sha=SHA256.Create();
            Require(stream.Length==size && Files.Hex(sha.ComputeHash(stream))==hash);
        }

        static void Contents(string folder,params string[] expected)
        {
            Policy.RejectLinks(folder);
            var names=new HashSet<string>(expected,StringComparer.Ordinal);
            foreach(string path in Directory.EnumerateFileSystemEntries(folder))
            {
                Require(names.Remove(Path.GetFileName(path)));
                Policy.RejectLinks(path);
            }
            Require(names.Count==0);
        }

        void Layout(string path)
        {
            Contents(path,"mods","resourcepacks","saves",".curseclient","minecraftinstance.json");
            Contents(Path.Combine(path,"resourcepacks"));
            Contents(Path.Combine(path,"saves"));
            Contents(Path.Combine(path,"mods"),files.Values.Select(f=>f.Name).ToArray());
        }

        string Verify(string path,string previous=null)
        {
            Layout(path);
            Require(Directory.GetCreationTimeUtc(path)>=reserved);
            var held=new List<FileStream>();
            try
            {
                byte[] Read(string file,int limit)
                {
                    var stream=Open(Path.Combine(path,file),held);
                    Require(stream.Length>0 && stream.Length<=limit);
                    using var reader=new BinaryReader(stream,Encoding.UTF8,true);
                    return reader.ReadBytes((int)stream.Length);
                }
                var json=Read("minecraftinstance.json",32*1024*1024);
                string digest=Files.Digest(json);
                CheckMetadata(json,Encoding.ASCII.GetString(Read(".curseclient",36)));
                foreach(var f in files.Values)
                    CheckJar(Open(Path.Combine(path,"mods",f.Name),held),f.Hash,f.Size);
                if(previous!=null)
                {
                    Require(previous==digest);
                    Layout(path);
                    const int disposition=4;
                    byte remove=1,keep=0;
                    for(int i=0;i<held.Count;i++)
                    {
                        if(SetFileInformationByHandle(held[i].SafeFileHandle,disposition,ref remove,1))continue;
                        // Undo pending deletions before closing any handles.
                        for(int j=0;j<i;j++)
                            SetFileInformationByHandle(held[j].SafeFileHandle,disposition,ref keep,1);
                        throw new IOException("Could not remove temporary files.");
                    }
                }
                return digest;
            }
            finally { foreach(var file in held)file.Dispose(); }
        }

        internal bool TryRemove(Dictionary<string,string> cached)
        {
            if(Interlocked.Exchange(ref attempted,1)!=0)return false;
            var copies=new List<FileStream>();
            bool moved=false;
            string quarantine=Path.Combine(parent,".modlink-import-"+Guid.NewGuid().ToString("N"));
            try
            {
                foreach(var f in files.Values)
                {
                    string path=cached[f.Hash];
                    Require(Regex.IsMatch(path,@"\A[a-zA-Z]:[\\/]") &&
                        !Path.GetFullPath(path).StartsWith(original+"\\",StringComparison.OrdinalIgnoreCase));
                    CheckJar(Open(path,copies,true),f.Hash,f.Size);
                }
                string digest=Verify(original);
                RequireAbsent(quarantine);
                Directory.Move(original,quarantine);
                moved=true;
                Verify(quarantine,digest);
                foreach(string dir in new[]{"mods","resourcepacks","saves",""})
                {
                    string path=Path.Combine(quarantine,dir);
                    Policy.RejectLinks(path);
                    Directory.Delete(path,false);
                }
                return true;
            }
            catch(Exception)
            {
                if(moved)
                {
                    try
                    {
                        Policy.RejectLinks(quarantine);
                        RequireAbsent(original);
                        Directory.Move(quarantine,original);
                    }
                    catch(Exception) { } // Leave the remaining data in place if the launcher reused the name.
                }
                return false;
            }
            finally { foreach(var copy in copies)copy.Dispose(); }
        }
    }
}
