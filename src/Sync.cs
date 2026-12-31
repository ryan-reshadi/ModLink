using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ModLink
{
    public sealed class SyncPlan
    {
        public int Changes { get; internal set; }
        public int Conflicts { get; internal set; }
        public List<ReviewItem> Review { get; } = new List<ReviewItem>();
        public List<string> Lines => Review.Select(i => i.Line).ToList();
        public List<PackFile> Downloads { get; } = new List<PackFile>();
        internal string Approval { get; set; }
        internal SyncRecord Next { get; } = new SyncRecord();
        internal List<SyncChange> Edits { get; } = new List<SyncChange>();
    }

    // Player records live outside the instance. A downloaded pack can never specify
    // the player's previous file list, staging directory or backup locations.
    public sealed class SyncRecord
    {
        public string Transaction { get; set; }
        public string PackId { get; set; }
        public int Version { get; set; }
        public string Fingerprint { get; set; }
        public string Digest { get; set; }
        public List<PackFile> Managed { get; set; } = new List<PackFile>();
    }

    public sealed class SyncChange
    {
        public string Path { get; set; }
        public string Before { get; set; }
        public string After { get; set; }
        public int MissingParents { get; set; }
    }

    public sealed class SyncJournal
    {
        public string Transaction { get; set; }
        public bool Committing { get; set; }
        public List<SyncChange> Edits { get; set; }
    }

    public static class Sync
    {
        static readonly StringComparer IgnoreCase = StringComparer.OrdinalIgnoreCase;

        // Hold a per-profile lock even when two windows selected different packs.
        sealed class Target
        {
            public readonly string Root, Record, Pending;

            public Target(string stateRoot, Profile profile)
            {
                Require(!string.IsNullOrWhiteSpace(stateRoot) && !string.IsNullOrWhiteSpace(profile.Root),
                    "Choose an instance first.");
                Root = Path.GetFullPath(profile.Root).TrimEnd(Path.DirectorySeparatorChar);
                Require(Path.GetDirectoryName(Root) != null, "Choose the instance directory.");
                var key = Files.Key(Root.ToUpperInvariant());
                Record = Path.Combine(Path.GetFullPath(stateRoot), "links", key + ".json");
                Pending = Record + ".pending";
            }

            public FileStream Acquire()
            {
                Policy.RejectLinks(Record);
                Policy.RejectLinks(Pending);
                Policy.RejectLinks(Record + ".lock");
                Directory.CreateDirectory(Path.GetDirectoryName(Record));
                return new FileStream(Record + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite,
                    FileShare.None, 4096, FileOptions.DeleteOnClose);
            }

            public SyncRecord Load() => File.Exists(Record) ? Json.Read<SyncRecord>(Record) : null;
            public string Resolve(string path) => Policy.Destination(Root, path);

            public string Stage(string transaction)
            {
                Require(Guid.TryParseExact(transaction, "N", out _), "Invalid recovery record.");
                var path = Path.Combine(Root, ".modlink-" + transaction);
                Policy.RejectLinks(path);
                return path;
            }
        }

        static void Require(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
        }

        static void CheckProfile(Target target, Profile profile)
        {
            Require(!profile.Locked, "This launcher controls the profile. Choose an editable custom instance.");
            Require(Directory.Exists(target.Root), "The selected instance no longer exists.");
            Policy.RejectLinks(target.Root);
        }

        static void CheckClosed(Target target)
        {
            // Supplement the UI's closed-game confirmation when a process holds the log.
            var logs = Path.Combine(target.Root, "logs");
            var latest = Path.Combine(logs, "latest.log");
            Policy.RejectLinks(latest);
            if (!File.Exists(latest)) return;
            try { using (File.Open(latest, FileMode.Open, FileAccess.Read, FileShare.None)) { } }
            catch (IOException e) { throw new IOException("Close Minecraft before updating this profile.", e); }
        }

        public static bool Linked(string stateRoot, Profile profile)
        {
            var target = new Target(stateRoot, profile);
            return Directory.Exists(target.Root) && File.Exists(target.Record);
        }

        public static void Unlink(string stateRoot, Profile profile)
        {
            var target = new Target(stateRoot, profile);
            using var guard = target.Acquire();
            Require(!File.Exists(target.Pending), "Recover the interrupted update before unlinking.");
            File.Delete(target.Record);
        }

        static PackFile Copy(PackFile item, string path) => new PackFile {
            Path = path, Size = item.Size, Sha256 = item.Sha256, Source = item.Source, Url = item.Url
        };

        static string CurrentHash(string file)
        {
            Require(!Directory.Exists(file), "A folder is blocking a pack file at " + file);
            return File.Exists(file) ? Files.Hash(file) : null;
        }

        static void ValidateRelease(Profile profile, Release release, SyncRecord old)
        {
            var pack = release.Manifest;
            Policy.Validate(pack);
            Require(!string.IsNullOrEmpty(release.Fingerprint) && !string.IsNullOrEmpty(release.Digest) &&
                !string.IsNullOrEmpty(pack.PackId), "Missing verified release identity.");
            Require(!string.IsNullOrWhiteSpace(pack.Minecraft) && !string.IsNullOrWhiteSpace(pack.Loader) &&
                IgnoreCase.Equals(profile.Minecraft, pack.Minecraft) && IgnoreCase.Equals(profile.Loader, pack.Loader) &&
                IgnoreCase.Equals(profile.LoaderVersion, pack.LoaderVersion),
                "Select an instance with Minecraft " + pack.Minecraft + " and " + pack.Loader + " " + pack.LoaderVersion + ".");
            if (old == null) return;
            Require(old.PackId == pack.PackId, "This instance belongs to another pack. Check your selection.");
            Require(old.Fingerprint == release.Fingerprint, "The publisher key changed. Verify who owns the release.");
            Require(pack.Version >= old.Version, "This release is older than the one installed.");
            Require(pack.Version != old.Version || old.Digest == release.Digest,
                "The publisher changed a previously installed release. Ask for a new version.");
        }

        public static SyncPlan Preview(string stateRoot, Profile profile, Release release)
        {
            var target = new Target(stateRoot, profile);
            CheckProfile(target, profile);
            using var guard = target.Acquire();
            return Inspect(target, profile, release);
        }

        static SyncPlan Inspect(Target target, Profile profile, Release release, bool duringCommit = false)
        {
            if (!duringCommit) Require(!File.Exists(target.Pending), "Recover the interrupted update before continuing.");
            var old = target.Load();
            ValidateRelease(profile, release, old);
            var pack = release.Manifest;
            var plan = new SyncPlan();
            plan.Next.PackId = pack.PackId;
            plan.Next.Version = pack.Version;
            plan.Next.Fingerprint = release.Fingerprint;
            plan.Next.Digest = release.Digest;
            var previous = (old?.Managed ?? new List<PackFile>()).ToDictionary(f => f.Path, IgnoreCase);
            var names = new HashSet<string>(pack.Files.Select(f => f.Path), IgnoreCase);
            var managed = new HashSet<string>(IgnoreCase);
            var inventory = new Dictionary<string, string>(IgnoreCase);
            var existing = new Dictionary<string, List<string>>(IgnoreCase);
            foreach (var f in previous.Values) Policy.CheckPath(f.Path);

            // Launchers can rename a JAR. Adopt a unique exact match without
            // renaming it, so later updates track the real path on this machine.
            if (pack.Files.Any(f => IsJar(f.Path) && !File.Exists(target.Resolve(f.Path))))
            {
                var mods = Path.Combine(target.Root, "mods");
                Policy.RejectLinks(mods);
                if (Directory.Exists(mods))
                {
                    foreach (var file in Directory.EnumerateFiles(mods, "*.jar", SearchOption.TopDirectoryOnly))
                    {
                        var name = "mods/" + Path.GetFileName(file);
                        if (names.Contains(name) || !Policy.Allowed(name)) continue;
                        var hash = Files.Hash(target.Resolve(name));
                        inventory[name] = hash;
                        if (!existing.ContainsKey(hash)) existing.Add(hash, new List<string>());
                        existing[hash].Add(name);
                    }
                }
            }

            void Conflict(string path, string why)
            {
                plan.Conflicts++;
                plan.Review.Add(new ReviewItem { Kind = "Conflict", Path = path, Detail = why, Line = "Conflict   " + path + " · " + why });
            }
            string ReadHash(string path)
            {
                if (!inventory.TryGetValue(path, out string hash))
                    inventory[path] = hash = CurrentHash(target.Resolve(path));
                return hash;
            }

            var jarHashes = new HashSet<string>();
            foreach (var item in pack.Files.OrderBy(f => f.Path, IgnoreCase))
            {
                var path = item.Path;
                if (IsJar(path) && !jarHashes.Add(item.Sha256))
                {
                    Conflict(path, "duplicate mod in this release");
                    continue;
                }
                var before = ReadHash(path);
                if (before == null && IsJar(path) && existing.TryGetValue(item.Sha256, out var matches))
                {
                    if (matches.Count != 1 || managed.Contains(matches[0]))
                    {
                        Conflict(path, "ambiguous matching mods");
                        continue;
                    }
                    path = matches[0];
                    before = ReadHash(path);
                }
                managed.Add(path);
                previous.TryGetValue(path, out var tracked);
                plan.Next.Managed.Add(Copy(item, path));
                if (before != null && tracked != null && !IgnoreCase.Equals(before, tracked.Sha256) &&
                    !IgnoreCase.Equals(before, item.Sha256))
                {
                    Conflict(path, "local edit");
                    continue;
                }
                if (IgnoreCase.Equals(before, item.Sha256))
                {
                    Require(new FileInfo(target.Resolve(path)).Length == item.Size,
                        "The release lists an incorrect file size for " + path);
                    if (tracked == null || !IgnoreCase.Equals(tracked.Sha256, before))
                    {
                        plan.Review.Add(new ReviewItem { Kind = "Adopt", Path = path, Detail = "", Line = "Adopt   " + path });
                        plan.Changes++;
                    }
                    continue;
                }
                if (before != null && tracked == null)
                {
                    Conflict(path, "a different local file exists");
                    continue;
                }
                plan.Downloads.Add(Copy(item, path));
                plan.Edits.Add(new SyncChange { Path = path, Before = before, After = item.Sha256 });
                string label = before != null ? "Update" : tracked != null ? "Repair" : "Add";
                string manual = item.Source == "manual" ? "manual download" : "";
                plan.Review.Add(new ReviewItem { Kind = label, Path = path, Detail = manual,
                    Line = label + "   " + path + (manual == "" ? "" : " · " + manual) });
            }

            foreach (var entry in previous.Values.OrderBy(f => f.Path, IgnoreCase))
            {
                if (managed.Contains(entry.Path)) continue;
                var current = ReadHash(entry.Path);
                if (current == null) continue;
                if (!IgnoreCase.Equals(current, entry.Sha256))
                {
                    Conflict(entry.Path, "locally changed file would be removed");
                    continue;
                }
                plan.Edits.Add(new SyncChange { Path = entry.Path, Before = current });
                plan.Review.Add(new ReviewItem { Kind = "Remove", Path = entry.Path, Detail = "", Line = "Remove   " + entry.Path });
            }
            plan.Changes += plan.Edits.Count;
            if (plan.Changes == 0 && plan.Conflicts == 0 && old?.Digest != release.Digest)
            {
                plan.Changes = 1;
                string note = "Record version " + pack.Version + " · files already match";
                plan.Review.Add(new ReviewItem { Kind = "Info", Path = "", Detail = note, Line = note });
            }
            if (plan.Review.Count == 0)
                plan.Review.Add(new ReviewItem { Kind = "Info", Path = "", Detail = "All managed files match this release.", Line = "All managed files match this release." });
            plan.Approval = Files.Key(string.Join("\n", target.Root, old?.Transaction,
                Files.Digest(Json.Encode(release)), string.Join("\n", plan.Lines),
                Files.Digest(Json.Encode(plan.Next.Managed))));
            return plan;
        }

        static bool IsJar(string path) => path.StartsWith("mods/", StringComparison.OrdinalIgnoreCase)
            && path.EndsWith(".jar", StringComparison.OrdinalIgnoreCase);

        static string Slot(string stage, int index, string suffix)
        {
            var file = Path.Combine(stage, index.ToString(System.Globalization.CultureInfo.InvariantCulture) + suffix);
            Policy.RejectLinks(file);
            return file;
        }

        static void Confirm(SyncPlan preview, SyncPlan approved)
        {
            Require(preview.Conflicts == 0, "Resolve all file conflicts before updating.");
            Require(approved != null && preview.Approval == approved.Approval,
                "The instance or release changed. Review the changes again.");
        }

        public static void Apply(string stateRoot, Profile profile, Release release, SyncPlan approved,
            Action<PackFile, string> fetch, Action<string> log)
        {
            var target = new Target(stateRoot, profile);
            CheckProfile(target, profile);
            using var guard = target.Acquire();
            CheckClosed(target);
            var plan = Inspect(target, profile, release);
            Confirm(plan, approved);
            if (plan.Changes == 0) return;

            var journal = new SyncJournal { Transaction = Guid.NewGuid().ToString("N"), Edits = plan.Edits };
            var stage = target.Stage(journal.Transaction);
            Require(!Directory.Exists(stage) && !File.Exists(stage), "Staging path already exists.");
            Json.Write(target.Pending, journal);
            try
            {
                // No live file moves until every download passes both checks.
                Directory.CreateDirectory(stage);
                var retrieve=AssetBlocks.Retriever(release.Manifest,plan.Downloads,fetch,i=>Slot(stage,i,".new"));
                for (int i = 0; i < plan.Downloads.Count; i++)
                {
                    var file = plan.Downloads[i];
                    log?.Invoke("Preparing " + file.Path);
                    var dest = Slot(stage, i, ".new");
                    retrieve(i);
                    Policy.RejectLinks(dest);
                    using (var stream = new FileStream(dest, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    {
                        Require(stream.Length == file.Size, "Incorrect size for " + file.Path);
                        stream.Flush(true);
                    }
                    Require(Files.Hash(dest) == file.Sha256, "Verification failed for " + file.Path);
                }

                CheckProfile(target, profile);
                CheckClosed(target);
                Confirm(Inspect(target, profile, release, true), approved);
                foreach (var edit in journal.Edits.Where(e => e.Before == null))
                {
                    var parent = Path.GetDirectoryName(target.Resolve(edit.Path));
                    while (parent != null && !IgnoreCase.Equals(target.Root, parent) && !Directory.Exists(parent))
                    {
                        edit.MissingParents++;
                        parent = Path.GetDirectoryName(parent);
                    }
                }
                journal.Committing = true;
                Json.Write(target.Pending, journal);
                for (int i = 0; i < journal.Edits.Count; i++)
                {
                    var edit = journal.Edits[i];
                    var path = target.Resolve(edit.Path);
                    var backup = Slot(stage, i, ".old");
                    var incoming = Slot(stage, i, ".new");
                    if (edit.After != null)
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(path));
                        Require(Files.Hash(incoming) == edit.After, "Staged bytes changed for " + edit.Path);
                    }
                    Require(CurrentHash(path) == edit.Before, "The file changed during the update: " + edit.Path);
                    if (edit.After == null) File.Move(path, backup);
                    else if (edit.Before == null) File.Move(incoming, path);
                    else File.Replace(incoming, path, backup);
                    if (edit.Before != null)
                        Require(Files.Hash(backup) == edit.Before, "A changed backup needs review for " + edit.Path);
                    log?.Invoke("Applied " + edit.Path);
                }

                // Replacing the player record is the single commit point. The
                // transaction id tells recovery whether to undo or finish cleanup.
                plan.Next.Transaction = journal.Transaction;
                Json.Write(target.Record, plan.Next);
            }
            finally
            {
                CompleteOrUndo(target);
            }
        }

        public static void Recover(string stateRoot, Profile profile)
        {
            var target = new Target(stateRoot, profile);
            if (!File.Exists(target.Pending)) return;
            CheckProfile(target, profile);
            using var guard = target.Acquire();
            CheckClosed(target);
            CompleteOrUndo(target);
        }

        static void CompleteOrUndo(Target target)
        {
            if (!File.Exists(target.Pending)) return;
            var journal = Json.Read<SyncJournal>(target.Pending);
            var stage = target.Stage(journal.Transaction);
            if (journal.Committing && target.Load()?.Transaction != journal.Transaction)
            {
                Require(Directory.Exists(stage), "The interrupted update is missing its recovery data.");
                for (int i = journal.Edits.Count - 1; i >= 0; i--)
                {
                    var edit = journal.Edits[i];
                    var path = target.Resolve(edit.Path);
                    var incoming = Slot(stage, i, ".new");
                    var backup = Slot(stage, i, ".old");
                    // Rollback is restartable. Moving an addition back to staging
                    // marks it as undone without deleting a later user edit.
                    if (edit.Before == null)
                    {
                        if (!File.Exists(incoming) && File.Exists(path))
                        {
                            Require(Files.Hash(path) == edit.After, "Recovery stopped at a local edit: " + edit.Path);
                            File.Move(path, incoming);
                        }
                        // Leave existing and nonempty folders alone. Multiple
                        // additions may have needed the same new directory.
                        var parent = Path.GetDirectoryName(path);
                        for (int n = 0; n < edit.MissingParents && parent != null && !IgnoreCase.Equals(parent, target.Root); n++)
                        {
                            if (Directory.Exists(parent))
                            {
                                if (Directory.EnumerateFileSystemEntries(parent).Any()) break;
                                Directory.Delete(parent, false);
                            }
                            parent = Path.GetDirectoryName(parent);
                        }
                    }
                    else if (File.Exists(backup))
                    {
                        Require(Files.Hash(backup) == edit.Before, "Backup verification failed for " + edit.Path);
                        if (!File.Exists(path)) File.Move(backup, path);
                        else
                        {
                            Require(Files.Hash(path) == edit.After, "Recovery stopped at a local edit: " + edit.Path);
                            File.Replace(backup, path, null);
                        }
                    }
                }
                journal.Committing = false;
                Json.Write(target.Pending, journal);
            }

            if (Directory.Exists(stage))
            {
                for (int i = 0; i < journal.Edits.Count; i++)
                {
                    File.Delete(Slot(stage, i, ".new"));
                    File.Delete(Slot(stage, i, ".old"));
                }
                Directory.Delete(stage, false);
            }
            File.Delete(target.Pending);
        }
    }
}
