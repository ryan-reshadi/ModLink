using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace ModLink
{
    internal static class SyncTests
    {
        public static void Run(string root)
        {
            var state = Path.Combine(root, "state");
            var game = Path.Combine(root, "game");
            var other = Path.Combine(root, "other");
            var bytes = new Dictionary<string, byte[]>();
            int assertions = 0;
            void Check(bool ok, string why)
            {
                if (!ok) throw new Exception("Sync failed: " + why);
                assertions++;
            }
            void Reject(Action call, string why, string fragment = null)
            {
                try { call(); }
                catch (Exception e) when (e is InvalidOperationException || e is IOException || e is InvalidDataException)
                {
                    Check(fragment == null || e.Message.IndexOf(fragment, StringComparison.OrdinalIgnoreCase) >= 0,
                        why + " rejected for an unexpected reason: " + e);
                    return;
                }
                throw new Exception("Sync should have refused " + why);
            }
            string Put(string dir, string relative, string text)
            {
                string path = Path.Combine(dir, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, text);
                return path;
            }
            string Get(string relative) => File.ReadAllText(Path.Combine(game, relative));
            Profile New(string dir) => new Profile {
                Root = Directory.CreateDirectory(dir).FullName, Name = "Example", Launcher = "Custom",
                Minecraft = "1.20.1", Loader = "Forge", LoaderVersion = "47.4.0"
            };
            PackFile Item(string path, string contents, string source = "asset")
            {
                var data = Encoding.UTF8.GetBytes(contents);
                string hash = Files.Digest(data);
                bytes[hash] = data;
                return new PackFile { Path = path, Sha256 = hash, Size = data.Length, Source = source };
            }
            Release Version(int version, params PackFile[] files)
            {
                var pack = new Manifest {
                    Name = "Test", PackId = "test-pack", Version = version, Publisher = "Test publisher",
                    Minecraft = "1.20.1", Loader = "Forge", LoaderVersion = "47.4.0", Files = files.ToList()
                };
                return new Release { Manifest = pack, Fingerprint = Files.Key("Alice"), Digest = Files.Digest(Json.Encode(pack)) };
            }
            var player = New(game);
            var otherPlayer = New(other);
            int fetches = 0;
            void Fetch(PackFile file, string local)
            {
                fetches++;
                File.WriteAllBytes(local, bytes[file.Sha256]);
            }
            SyncPlan Preview(Release r) => Sync.Preview(state, player, r);
            void Apply(Release r) => Sync.Apply(state, player, r, Preview(r), Fetch, null);
            bool Clean() => !Directory.EnumerateDirectories(game, ".modlink-*").Any() &&
                !Directory.EnumerateFiles(state, "*.pending", SearchOption.AllDirectories).Any();

            const string settings = "config/example.toml", mod = "mods/example.jar", script = "kubejs/client_scripts/example.js";
            var v1 = Version(1, Item(settings, "play"), Item(mod, "example", "manual"));
            Check(!Sync.Linked(state, player), "empty profile should start unlinked");
            Check(Preview(v1).Downloads.Count == 2 && !Directory.EnumerateFileSystemEntries(game).Any(),
                "empty profile preview writes nothing into the game");
            player.Locked = true;
            Reject(() => Preview(v1), "a launcher lock", "editable");
            player.Locked = false;
            player.LoaderVersion = "47.3.3";
            Reject(() => Preview(v1), "different loader versions", "47.4.0");
            player.LoaderVersion = "47.4.0";
            player.Minecraft = "1.21";
            Reject(() => Preview(v1), "different Minecraft versions", "1.20.1");
            player.Minecraft = "1.20.1";
            player.Loader = "Fabric";
            Reject(() => Preview(v1), "different loaders", "Forge");
            player.Loader = "Forge";
            Reject(() => Preview(Version(1, Item("config/../options.txt", "x"))), "traversal");
            Reject(() => Preview(Version(1, Item("config/craftedcore/cache/example.json", "x"))), "protected cache");
            Reject(() => Preview(Version(1, Item("mods/t.jar", "a"), Item("mods/T.jar", "b"))), "case collisions");
            Reject(() => Preview(Version(1, Item("mods/t.jar", "a", "modrinth"))), "download missing approved link");
            Check(Preview(Version(1, Item("mods/t.jar", "a"), Item("mods/new.jar", "a"))).Conflicts == 1,
                "duplicate JAR content is blocked");
            Reject(() => Sync.Apply(state, player, v1, Preview(v1), (f, p) => File.WriteAllText(p, "x"), null),
                "bad download length", "size");
            Reject(() => Sync.Apply(state, player, v1, Preview(v1), (f, p) => File.WriteAllBytes(p, new byte[f.Size]), null),
                "wrong bytes of same length", "verification");
            Check(Clean() && !Sync.Linked(state, player), "a failed download created no profile or work files");
            var first = Version(1, Item(script, "first"), Item("kubejs/client_scripts/second.js", "last"));
            Reject(() => Sync.Apply(state, player, first, Preview(first), Fetch, _ =>
            {
                if (File.Exists(Path.Combine(game, "kubejs/client_scripts/second.js")))
                    throw new IOException("stop first install");
            }), "interruption of first install", "stop first install");
            Check(!Directory.EnumerateFileSystemEntries(game).Any() && !Sync.Linked(state, player),
                "failed first install leaves no directories");
            fetches = 0;
            Apply(v1);
            Check(fetches == 2 && Get(settings) == "play" && Get(mod) == "example" && Sync.Linked(state, player),
                "first install into empty profile");
            Check(Preview(v1).Changes == 0, "unchanged release produces no work");
            Check(Preview(v1).Review.Single().Kind == "Info" && Preview(v1).Review.Single().Detail.Contains("match"), "no-op review item");
            Apply(v1);
            Check(fetches == 2 && Clean(), "no download for unchanged files");
            var wrongSize = Version(2, Item(mod, "example"));
            wrongSize.Manifest.Files[0].Size++;
            Reject(() => Preview(wrongSize), "incorrect length of an existing file", "file size");
            var secondKey = Version(2, Item(settings, "play"));
            secondKey.Fingerprint = Files.Key("Bob");
            Reject(() => Preview(secondKey), "publisher key change", "key changed");
            var secondPack = Version(2, Item(settings, "play"));
            secondPack.Manifest.PackId = "different";
            Reject(() => Preview(secondPack), "another pack", "another pack");
            Reject(() => Preview(Version(1, Item(settings, "changed"))), "reused release version", "previously installed");

            Put(other, mod, "unrelated");
            Put(game, "options.txt", "bindings");
            Put(game, "config/craftedcore/cache/player_profiles/cache.json", "local");
            Put(game, "mods/extra.jar", "third party");
            var v2 = Version(2, Item(settings, "next"), Item(script, "hello"));
            var reviewed = Preview(v2);
            Check(reviewed.Changes == 3 && reviewed.Downloads.Count == 2, "add, replace and retire");
            Check(reviewed.Review.Count(i => i.Kind == "Add") == 1 && reviewed.Review.Count(i => i.Kind == "Update") == 1 &&
                reviewed.Review.Count(i => i.Kind == "Remove") == 1 && reviewed.Review.Count == 3,
                "review items describe an addition, an update and a removal: "+string.Join(",",reviewed.Review.Select(i=>i.Kind+" "+i.Path)));
            Put(game, mod, "local change");
            Check(Preview(v2).Conflicts == 1, "removed mod with local edits is a conflict");
            Check(Preview(v2).Review.Any(i => i.Kind == "Conflict" && i.Path == mod && i.Detail != null), "conflict review item");
            Reject(() => Sync.Apply(state, player, v2, reviewed, Fetch, null), "stale approval after local edit", "conflict");
            Put(game, mod, "example");
            Put(game, script, "a player's script");
            Reject(() => Apply(v2), "overwriting a user's own script", "conflict");
            Put(game, script, "hello");
            Reject(() => Sync.Apply(state, player, v2, reviewed, Fetch, null), "unreviewed file adoption", "review");
            File.Delete(Path.Combine(game, script));

            var logPath = Put(game, "logs/latest.log", "Game running");
            using (File.Open(logPath, FileMode.Open, FileAccess.Read, FileShare.None))
                Reject(() => Apply(v2), "open instance log", "close Minecraft");
            Reject(() => Sync.Apply(state, player, v2, reviewed, (f, p) =>
            {
                Fetch(f, p);
                Put(game, settings, "user edit");
            }, null), "local edit while staging", "conflict");
            Check(Get(settings) == "user edit" && Clean(), "stale review protects the edit");
            Put(game, settings, "play");

            // Fail after all file moves but before the linked version is committed.
            Reject(() => Sync.Apply(state, player, v2, reviewed, Fetch, _ =>
            {
                if (!File.Exists(Path.Combine(game, mod))) throw new IOException("simulated failure");
            }), "interrupted commit", "simulated failure");
            Check(Clean() && Preview(v1).Changes == 0 && Get(mod) == "example" && Get(settings) == "play" &&
                !File.Exists(Path.Combine(game, script)), "rollback restores deletions, replacements and additions");

            // A locked target can prevent rollback too. A later process must be
            // able to resume from disk without relying on the original plan.
            FileStream hold = null;
            try
            {
                Reject(() => Sync.Apply(state, player, v2, reviewed, Fetch, _ =>
                {
                    if (Get(settings) != "next") return;
                    hold = File.Open(Path.Combine(game, settings), FileMode.Open, FileAccess.Read, FileShare.None);
                    throw new IOException("simulated interrupted rollback");
                }), "interrupted rollback");
                Check(!Clean(), "journal retained after incomplete rollback");
                Reject(() => Preview(v2), "unresolved transaction", "recover");
                Reject(() => Sync.Unlink(state, player), "unlink during recovery", "recover");
            }
            finally { hold?.Dispose(); }
            Sync.Recover(state, New(game));
            Sync.Recover(state, New(game));
            Check(Clean() && Preview(v1).Changes == 0, "recovery is repeatable");

            Apply(v2);
            Check(Get(settings) == "next" && Get(script) == "hello" && !File.Exists(Path.Combine(game, mod)),
                "successful incremental update");
            Reject(() => Preview(v1), "downgrade", "older");
            File.Delete(Path.Combine(game, script));
            Check(Preview(v2).Downloads.Single().Path == script, "repair requests only the missing file");
            Apply(v2);
            Check(Get(script) == "hello" && Preview(v2).Changes == 0, "repair applied");
            Check(Get("options.txt") == "bindings" && Get("config/craftedcore/cache/player_profiles/cache.json") == "local" &&
                Get("mods/extra.jar") == "third party" && File.ReadAllText(Path.Combine(other, mod)) == "unrelated" &&
                !Sync.Linked(state, otherPlayer), "personal files and separate profiles stay untouched");
            Sync.Unlink(state, player);
            Check(!Sync.Linked(state, player) && Get(script) == "hello" && Get(settings) == "next", "unlink preserves the instance");

            Put(game, "mods/renamed.jar", "example");
            var aliases = Version(1, Item(mod, "example", "manual"));
            Put(game, "mods/copy.jar", "example");
            Check(Preview(aliases).Conflicts == 1, "multiple matching names prevent automatic adoption");
            File.Delete(Path.Combine(game, "mods/copy.jar"));
            var adoption = Preview(aliases);
            Check(adoption.Downloads.Count == 0 && adoption.Changes == 1 && adoption.Lines.Single().Contains("renamed.jar") &&
                adoption.Review.Single().Kind == "Adopt",
                "same bytes under a different mod name are offered for adoption");
            int was = fetches;
            Apply(aliases);
            Check(was == fetches && Preview(aliases).Changes == 0 && !File.Exists(Path.Combine(game, mod)),
                "no duplicate JAR or unnecessary manual download");
            Apply(Version(2, Item(mod, "newmod")));
            Check(!File.Exists(Path.Combine(game, "mods/renamed.jar")) && Get(mod) == "newmod" &&
                Get("mods/extra.jar") == "third party" && Clean(), "adopted filename tracked for future updates");
            var sameFilesNewVersion = Version(3, Item(mod, "newmod"));
            var metadataOnly = Preview(sameFilesNewVersion);
            Check(metadataOnly.Changes == 1 && metadataOnly.Downloads.Count == 0, "new version with identical files");
            Apply(sameFilesNewVersion);
            Check(Preview(sameFilesNewVersion).Changes == 0, "new version recorded");
            Console.WriteLine("Sync checks passed: " + assertions);
        }
    }
}
