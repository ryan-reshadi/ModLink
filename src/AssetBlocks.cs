using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace ModLink
{
    // Format 2 stores smaller files together. Members are indices in the signed
    // file list. The compressed stream contains bytes only, never paths or commands.
    public sealed class AssetBlock
    {
        public string Sha256 { get; set; }
        public long Size { get; set; }
        public List<int> Members { get; set; }

        internal PackFile Transfer() => new PackFile {
            Path="shared release data", Source="asset", Url="", Sha256=Sha256, Size=Size
        };
    }

    public static class AssetBlocks
    {
        const int MaxMembers=256, MaxExpanded=16*1024*1024, MaxMember=MaxExpanded/2;
        const int MaxCompressed=MaxExpanded+1024*1024;

        internal static void Validate(Manifest m)
        {
            if(m.Format==1)
            {
                if(m.Blocks!=null) throw new InvalidDataException("Unexpected grouped files in a legacy release.");
                return;
            }
            if(m.Blocks==null || m.Blocks.Count==0 || m.Blocks.Count>m.Files.Count/2)
                throw new InvalidDataException("Invalid number of compressed assets.");
            var assets=new Dictionary<string,long>();
            foreach(var f in m.Files.Where(f=>f.Source=="asset"))
            {
                if(assets.TryGetValue(f.Sha256,out long size) && size!=f.Size)
                    throw new InvalidDataException("Conflicting sizes for the same shared file.");
                assets[f.Sha256]=f.Size;
            }
            var used=new HashSet<string>();
            var blobs=new HashSet<string>();
            foreach(var block in m.Blocks)
            {
                if(block==null || block.Members==null || block.Members.Count<2 || block.Members.Count>MaxMembers ||
                   block.Size<=0 || block.Size>MaxCompressed || !Regex.IsMatch(block.Sha256??"", @"\A[0-9a-f]{64}\z") ||
                   assets.ContainsKey(block.Sha256) || !blobs.Add(block.Sha256))
                    throw new InvalidDataException("Invalid compressed asset.");
                long sum=0;
                foreach(int index in block.Members)
                {
                    if(index<0 || index>=m.Files.Count) throw new InvalidDataException("Invalid file index.");
                    var file=m.Files[index];
                    if(file.Source!="asset" || !used.Add(file.Sha256) || file.Size>MaxMember || (sum+=file.Size)>MaxExpanded)
                        throw new InvalidDataException("Invalid or oversized compressed file group.");
                }
            }
        }

        internal static HashSet<string> Compact(Manifest m,Profile profile,string folder,CancellationToken token,Func<string,byte[]> outputFor=null)
        {
            var grouped=new HashSet<string>();
            var unique=new HashSet<string>();
            var selected=Enumerable.Range(0,m.Files.Count).Where(i=>{
                var f=m.Files[i];
                return f.Source=="asset" && f.Size<=MaxMember && unique.Add(f.Sha256);
            }).ToList();
            if(selected.Count<24)return grouped;
            var blocks=new List<AssetBlock>();
            var pending=new List<int>();
            long raw=0;
            void Flush()
            {
                if(pending.Count>1)
                {
                    using var data=new MemoryStream();
                    using(var compressed=new GZipStream(data,CompressionLevel.Optimal,true))
                    {
                        foreach(int index in pending)
                        {
                            token.ThrowIfCancellationRequested();
                            var file=m.Files[index];
                            using Stream input=outputFor?.Invoke(file.Path) is byte[] generated
                                ? new MemoryStream(generated,false) : File.OpenRead(Policy.Destination(profile.Root,file.Path));
                            if(input.Length!=file.Size)throw new IOException("Rescan "+file.Path+" after changes.");
                            using var reader=new BinaryReader(input);
                            byte[] contents=reader.ReadBytes((int)file.Size);
                            if(contents.Length!=file.Size || Files.Digest(contents)!=file.Sha256)
                                throw new IOException("Shared content changed after review. Rescan "+file.Path);
                            compressed.Write(contents,0,contents.Length);
                            grouped.Add(file.Sha256);
                        }
                    }
                    byte[] bytes=data.ToArray();
                    var block=new AssetBlock{Size=bytes.Length,Sha256=Files.Digest(bytes),Members=pending};
                    using(var output=File.Open(Path.Combine(folder,block.Transfer().AssetName),FileMode.CreateNew,FileAccess.Write))
                        output.Write(bytes,0,bytes.Length);
                    blocks.Add(block);
                }
                pending=new List<int>();
                raw=0;
            }
            // Keep binaries separate from frequently changed scripts and configs.
            foreach(var partition in selected.GroupBy(i=>m.Files[i].Path.Split('/')[0].ToLowerInvariant()))
            {
                foreach(int index in partition)
                {
                    long length=m.Files[index].Size;
                    if(pending.Count>=MaxMembers || raw+length>MaxExpanded)Flush();
                    pending.Add(index);raw+=length;
                }
                Flush();
            }
            if(blocks.Count==0)return grouped;
            m.Blocks=blocks;
            m.Format=2;
            Validate(m);
            return grouped;
        }

        static Dictionary<string,AssetBlock> Index(Manifest manifest)
        {
            var index=new Dictionary<string,AssetBlock>();
            if(manifest.Blocks!=null)
                foreach(var block in manifest.Blocks)
                    foreach(var i in block.Members)index.Add(manifest.Files[i].Sha256,block);
            return index;
        }

        public static List<PackFile> Physical(Manifest manifest)
        {
            var map=Index(manifest);
            return manifest.Files.Where(f=>f.Source=="asset")
                .Select(f=>map.TryGetValue(f.Sha256,out var block)?block.Transfer():f)
                .GroupBy(f=>f.Sha256).Select(g=>g.First()).ToList();
        }

        public static long TransferSize(Manifest manifest,IEnumerable<PackFile> requested)
        {
            var map=Index(manifest);
            var counted=new HashSet<AssetBlock>();
            long total=0;
            foreach(var f in requested)
                if(f.Source=="asset" && map.TryGetValue(f.Sha256,out var block))
                {
                    if(counted.Add(block))total+=block.Size;
                }
                else total+=f.Size;
            return total;
        }

        // Reuse the journal's numbered staging slots. A cancellation, corrupted
        // stream or process crash leaves no separate download cache to recover.
        internal static Action<int> Retriever(Manifest m,List<PackFile> needed,Action<PackFile,string> fetch,Func<int,string> slot)
        {
            var map=Index(m);
            var done=new HashSet<AssetBlock>();
            var requests=Enumerable.Range(0,needed.Count).Where(i=>needed[i].Source=="asset")
                .ToLookup(i=>needed[i].Sha256);
            return i=>{
                var f=needed[i];
                string path=slot(i);
                if(f.Source!="asset" || !map.TryGetValue(f.Sha256,out var block))
                {
                    fetch(new PackFile{Path=f.Path,Source=f.Source,Url=f.Url,Sha256=f.Sha256,Size=f.Size},path);
                    return;
                }
                if(!done.Add(block))return;
                fetch(block.Transfer(),path);
                Policy.RejectLinks(path);
                byte[] data;
                using(var input=File.OpenRead(path))
                {
                    if(input.Length!=block.Size)throw new InvalidDataException("Incomplete compressed asset.");
                    using var reader=new BinaryReader(input);
                    data=reader.ReadBytes((int)block.Size);
                }
                if(Files.Digest(data)!=block.Sha256)throw new InvalidDataException("Compressed asset failed verification.");
                File.Delete(path);
                using var stream=new GZipStream(new MemoryStream(data),CompressionMode.Decompress);
                using var decoded=new BinaryReader(stream);
                foreach(var index in block.Members)
                {
                    var member=m.Files[index];
                    byte[] bytes=decoded.ReadBytes((int)member.Size);
                    if(bytes.Length!=member.Size || Files.Digest(bytes)!=member.Sha256)
                        throw new InvalidDataException("Invalid compressed content for "+member.Path);
                    foreach(var target in requests[member.Sha256])
                    {
                        using var output=File.Open(slot(target),FileMode.CreateNew,FileAccess.Write,FileShare.None);
                        output.Write(bytes,0,bytes.Length);
                    }
                }
                if(stream.ReadByte()!=-1)throw new InvalidDataException("Compressed data exceeds its declared length.");
            };
        }
    }
}
