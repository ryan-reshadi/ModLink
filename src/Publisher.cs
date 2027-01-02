using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace ModLink
{
    // The creator's persistent record stores selections, never a second copy of the pack.
    public sealed class Publication
    {
        public Manifest Last { get; set; }
        public string Invite { get; set; }
        public List<string> SkippedMods { get; set; }
        // Local only. Distinguish new files from ones the publisher left out.
        public List<string> SeenPaths { get; set; }
        // Keep verified builds recognizable even after the next build replaces them on disk.
        public List<string> CustomBuildHashes { get; set; }
        public bool RequiresRules { get; set; }
    }

    // One review line for display. Line keeps the plain text used for records and tests.
    public sealed class ReviewItem
    {
        public string Kind { get; set; }
        public string Path { get; set; }
        public string Detail { get; set; }
        public string Line { get; set; }
    }

    public sealed class Selection : System.ComponentModel.INotifyPropertyChanged
    {
        bool included, bundled;
        public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;
        public void Refresh() => PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(""));
        internal byte[] ReleaseCopy { get; private set; }
        internal bool Required { get; set; }
        internal bool CustomJar { get; set; }
        internal BundleApproval Approval { get; set; }
        public bool ApprovedBundle => Approval!=null;
        internal bool LocalBuild { get; set; }
        internal bool NewScript { get; set; }
        public bool CanSelect => !Required;
        public bool CanBundle => ReleaseCopy==null && !CustomJar && !NewScript;
        public bool Include { get => Required || included; set { if (CanSelect && included!=value) { included=value; Refresh(); } } }
        public bool Bundle { get => !CanBundle || bundled; set { if (CanBundle && bundled!=value) { bundled=value; Refresh(); } } }
        internal void SetReleaseCopy(byte[] bytes)
        {
            Required=true;
            ReleaseCopy=bytes;
        }
        public Candidate File { get; set; }
        public string Path => File.Path;
        public string Method => Bundle ? (ApprovedBundle ? "Approved bundle" : "In release") :
            Policy.ValidUrl("modrinth",File.Url) ? "Modrinth" :
            File.CurseForge!=null && File.MatchedHash!=null ? "CurseForge" :
            string.IsNullOrEmpty(File.Url) ? "Manual file" : "Manual link";
        // Selecting a file only adds it to the release. Only Bundle includes a copy.
        public string SourceHelp => ReleaseCopy!=null ? "This profile's publishing rules prepare and bundle this file automatically." :
            CustomJar ? "This profile automatically bundles the installed copy of this custom mod when selected." :
            ApprovedBundle && Bundle ? "This exact mod is approved for redistribution with its license notice, so clear Bundle to use another source." :
            NewScript ? "New KubeJS scripts are bundled automatically. Clear the left checkbox to leave this script out." :
            Method == "In release" ?
            "A copy of this file is included in the release, so use Bundle only when you have permission to distribute it." :
            Method == "Modrinth" ? "Players download the exact file from Modrinth using the recorded link, so no copy is bundled." :
            Method == "CurseForge" ? "Players can import the exact mod through CurseForge or supply the matching file." :
            Method == "Manual link" ? "Selecting this file records the author’s download page, and players must supply the exact file after opening it." :
            "Selecting this file adds it to the release but does not allow bundling a copy, so players must supply the exact original from its author.";
        public string IncludeName => "Include " + Path;
        public string BundleName => "Bundle " + Path;
        public string Size => Format.Bytes(ReleaseCopy?.LongLength??File.Size);
    }

    public static class Format
    {
        public static string Count(int value,string noun) => value+" "+noun+(value==1?"":"s");
        public static string Bytes(long count) => count < 1024 ? count + " B" :
            count < 1048576 ? (count/1024d).ToString("0.#")+" KB" : (count/1048576d).ToString("0.##")+" MB";
    }

    public static class Publisher
    {
        internal static string Record(string state, Profile profile) =>
            Path.Combine(state,"published",Files.Key(Path.GetFullPath(profile.Root).TrimEnd('\\').ToUpperInvariant())+".json");

        public static Publication Previous(string state, Profile profile)
        {
            string record = Record(state,profile);
            return File.Exists(record) ? Json.Read<Publication>(record) : new Publication();
        }

        public static List<Selection> SelectFiles(string state,Profile profile,Publication prior,List<Candidate> files)
        {
            var selections=Restore(files,prior.Last,prior.SkippedMods);
            var rules=LoadRules(state,profile,prior.Last?.PackId,prior.RequiresRules);
            rules?.Apply(profile,prior,selections);
            BundleApproval.Apply(state,profile,selections,prior.Last);
            return selections;
        }

        static PublishRules LoadRules(string state,Profile profile,string id,bool required) =>
            !required && BundleApproval.OnlyApprovals(state,profile) ? null : PublishRules.Load(state,profile,id,required);

        public static List<Selection> Restore(List<Candidate> files, Manifest last, List<string> skippedMods=null)
        {
            var prior = last?.Files.ToDictionary(f=>f.Path, StringComparer.OrdinalIgnoreCase);
            var skipped = new HashSet<string>(skippedMods??new List<string>(),StringComparer.OrdinalIgnoreCase);
            var items = new List<Selection>();
            foreach (var item in files)
            {
                Policy.CheckPath(item.Path);
                PackFile saved = null;
                prior?.TryGetValue(item.Path,out saved);
                // Changes to a mod invalidate any prior permission or URL assumptions.
                bool jar = item.Path.EndsWith(".jar",StringComparison.OrdinalIgnoreCase);
                bool resource = item.Path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
                items.Add(new Selection {
                    File=item, Include=saved!=null || (item.Suggested && !skipped.Contains(item.Path)),
                    Bundle= !jar && !resource && (saved!=null ? saved.Source=="asset" : string.IsNullOrEmpty(item.Url))
                });
            }
            return items;
        }

        public static HashSet<string> NewFiles(Publication prior,IEnumerable<Selection> choices)
        {
            var added=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if(prior.Last==null)return added;
            var seen=new HashSet<string>(prior.SeenPaths??prior.Last.Files.Select(f=>f.Path).ToList(),StringComparer.OrdinalIgnoreCase);
            foreach(var row in choices)if(!seen.Contains(row.Path))added.Add(row.Path);
            return added;
        }

        public static Manifest Prepare(Profile profile, string id, string name, string creator, int version, string notes,
            IEnumerable<Selection> selection, CancellationToken token, Manifest previous=null)
        {
            if (profile.Locked) throw new InvalidOperationException("Select an editable profile.");
            var manifest = new Manifest {
                Name=name, Publisher=creator, PackId=id, Version=version, Notes=notes,
                Minecraft=profile.Minecraft, Loader=profile.Loader, LoaderVersion=profile.LoaderVersion
            };
            var prior=previous?.Files.ToDictionary(f=>f.Path,StringComparer.OrdinalIgnoreCase);
            foreach (var row in selection.Where(s=>s.Include).OrderBy(s=>s.Path,StringComparer.OrdinalIgnoreCase))
            {
                token.ThrowIfCancellationRequested();
                if(BundleApproval.IsNotice(row.Path))
                    throw new InvalidDataException("This path is reserved for generated mod licenses. Deselect "+row.Path);
                if(row.ReleaseCopy!=null)
                {
                    manifest.RequiresRules=true;
                    manifest.Files.Add(new PackFile {Path=row.Path,Size=row.ReleaseCopy.Length,
                        Sha256=Files.Digest(row.ReleaseCopy),Source="asset",Url=""});
                    continue;
                }
                string path=Policy.Destination(profile.Root,row.Path);
                long size = new FileInfo(path).Length;
                if (size!=row.File.Size || size>Policy.MaxFile)
                    throw new IOException("File changed since scanning or exceeds 512 MiB. Rescan " + row.Path);
                string digest=Files.Hash(path),url=row.File.Url;
                if(row.File.MatchedHash!=null && row.File.MatchedHash!=digest)
                    throw new IOException("This file changed after source matching. Rescan "+row.Path);
                if(!row.Bundle && !Policy.ValidUrl("modrinth",url) && prior!=null && prior.TryGetValue(row.Path,out var old)
                    && old.Sha256==digest && old.Source=="modrinth" && Policy.ValidUrl("modrinth",old.Url))
                    url=old.Url;
                var source = row.Bundle ? "asset" : Policy.ValidUrl("modrinth",url) ? "modrinth" : "manual";
                manifest.Files.Add(new PackFile {
                    Path=row.Path, Size=size, Sha256=digest, Source=source,
                    Url=row.Bundle || !Policy.ValidUrl(source,url) ? "" : url,
                    CurseForge=!row.Bundle && row.File.MatchedHash==digest ? row.File.CurseForge : null
                });
                if(row.Bundle && row.ApprovedBundle)row.Approval.AddNotice(profile,manifest,row.Path,digest);
            }
            Policy.Validate(manifest);
            return manifest;
        }

        public static List<ReviewItem> DescribeItems(Manifest next, Manifest last)
        {
            var items = new List<ReviewItem>();
            var before = (last?.Files ?? new List<PackFile>()).ToDictionary(f=>f.Path,StringComparer.OrdinalIgnoreCase);
            foreach (var file in next.Files)
            {
                string label="Add";
                if (before.TryGetValue(file.Path,out var prev))
                {
                    before.Remove(file.Path);
                    label=prev.Sha256==file.Sha256 && prev.Source==file.Source && prev.Url==file.Url &&
                        prev.CurseForge?.Project==file.CurseForge?.Project && prev.CurseForge?.File==file.CurseForge?.File ? "Keep" : "Update";
                }
                items.Add(new ReviewItem{Kind=label,Path=file.Path,Detail=file.Source,Line=$"{label,-8} {file.Source,-9} {file.Path}"});
            }
            foreach (var file in before.Values)
                items.Add(new ReviewItem{Kind="Remove",Path=file.Path,Detail="",Line="Remove             " + file.Path});
            return items;
        }

        public static List<string> Describe(Manifest next, Manifest last) => DescribeItems(next,last).Select(i=>i.Line).ToList();

        internal static PublishRules CheckRules(string state,Profile profile,Manifest manifest,CancellationToken token)
        {
            var rules=LoadRules(state,profile,manifest.PackId,manifest.RequiresRules || Previous(state,profile).RequiresRules);
            rules?.Validate(profile,manifest,token);
            return rules;
        }

        public static string Export(string state, Profile profile, Manifest manifest, string output, CancellationToken token)
        {
            Policy.Validate(manifest);
            if (profile.Locked) throw new InvalidOperationException("Choose an editable instance.");
            var rules=CheckRules(state,profile,manifest,token);
            var notices=BundleApproval.Outputs(state,profile,manifest,token);
            byte[] Generated(string path)=>notices.TryGetValue(path,out var bytes)?bytes:rules?.Output(path);
            string root=Path.GetFullPath(output).TrimEnd('\\')+"\\";
            if (root.StartsWith(Path.GetFullPath(profile.Root).TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase))
                throw new IOException("Choose a release folder outside the game instance.");
            Policy.RejectLinks(root);
            string final=Path.Combine(root,manifest.PackId+"-v"+manifest.Version);
            if (Directory.Exists(final)) throw new IOException("This release folder already exists. Choose a new version or destination.");
            string temp=Path.Combine(root,".preparing-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            try
            {
                var grouped=AssetBlocks.Compact(manifest,profile,temp,token,Generated);
                foreach(var file in manifest.Files)
                {
                    token.ThrowIfCancellationRequested();
                    byte[] generated=Generated(file.Path);
                    if(generated!=null)
                    {
                        if(!grouped.Contains(file.Sha256))
                        {
                            string target=Path.Combine(temp,file.AssetName);
                            if(!File.Exists(target))File.WriteAllBytes(target,generated);
                            if(Files.Hash(target)!=file.Sha256)throw new IOException("Release copy changed: "+file.Path);
                        }
                        continue;
                    }
                    string source=Policy.Destination(profile.Root,file.Path);
                    string check=source;
                    if (file.Source=="asset" && !grouped.Contains(file.Sha256))
                    {
                        check=Path.Combine(temp,file.AssetName);
                        if (!File.Exists(check)) File.Copy(source,check);
                    }
                    if (new FileInfo(check).Length!=file.Size || Files.Hash(check)!=file.Sha256)
                        throw new IOException(file.Path+" changed after review. Rescan the profile.");
                }
                var envelope=Signing.Sign(state,manifest);
                Signing.Verify(envelope);
                File.WriteAllBytes(Path.Combine(temp,"pack.json"),envelope);
                token.ThrowIfCancellationRequested();
                Directory.Move(temp,final);
                return final;
            }
            finally { if(Directory.Exists(temp)) CleanExport(temp); }
        }

        // Only remove generated files from our own work directory.
        public static void CleanExport(string folder)
        {
            Policy.RejectLinks(folder);
            foreach(string path in Directory.EnumerateFiles(folder))
            {
                string name=Path.GetFileName(path);
                if (name=="pack.json" || (name.StartsWith("file-") && name.EndsWith(".bin") && name.Length==73))
                    File.Delete(path);
            }
            Directory.Delete(folder,false);
        }

        public static void Save(string state,Profile profile,Manifest manifest,string invite,IEnumerable<Selection> choices=null)
        {
            var skipped=choices?.Where(f=>f.File.Suggested&&!f.Include).Select(f=>f.Path).ToList();
            Json.Write(Record(state,profile),new Publication{Last=manifest, Invite=invite, SkippedMods=skipped,
                CustomBuildHashes=choices?.Where(r=>r.LocalBuild && r.Include).Select(r=>r.File.MatchedHash).Distinct().ToList(),
                RequiresRules=manifest.RequiresRules || (Directory.Exists(PublishRules.Folder(state,profile)) && !BundleApproval.OnlyApprovals(state,profile)),
                SeenPaths=choices?.Select(f=>f.Path).ToList()});
        }
    }
}
