using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace ModLink
{
    internal static class IntegrationTests
    {
        // Every input, launcher directory and signing key belongs to this fixture.
        public static void Run(string root)
        {
            int checks = 0;
            void Check(bool ok, string message)
            {
                if (!ok) throw new Exception("Integration test failed: " + message);
                checks++;
            }
            string Put(string folder, string relative, string contents)
            {
                var file = Path.Combine(folder, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                File.WriteAllText(file, contents);
                return file;
            }
            string Read(string folder, string relative) => File.ReadAllText(Path.Combine(folder, relative));

            var creator = Path.Combine(root, "creator");
            var subscriber = Path.Combine(root, "player");
            var exports = Path.Combine(root, "releases");
            var source = Path.Combine(root, "cf", "instances", "Hilltop");
            var prism = Path.Combine(root, "prism", "instances", "Weekend");
            var game = Directory.CreateDirectory(Path.Combine(prism, ".minecraft")).FullName;
            var modrinth = Path.Combine(root, "modrinth", "profiles", "Another Player");
            const string cfData = "{\"name\":\"Hilltop\",\"isUnlocked\":true,\"gameVersion\":\"1.20.1\",\"baseModLoader\":{\"name\":\"forge-47.4.0\"}}";
            const string prismData = "{\"components\":[{\"uid\":\"net.minecraft\",\"version\":\"1.20.1\"},{\"uid\":\"net.minecraftforge\",\"version\":\"47.4.0\"}]}";
            const string modData = "{\"metadata\":{\"name\":\"Another Player\",\"game_version\":\"1.20.1\",\"loader\":\"forge\",\"loader_version\":\"47.4.0\"}}";
            Put(source, "minecraftinstance.json", cfData);
            Put(prism, "mmc-pack.json", prismData);
            Put(prism, "instance.cfg", "name=Weekend\nManagedPack=false");
            Put(modrinth, "profile.json", modData);

            const string controls = "options.txt", cache = "config/craftedcore/cache/player_profiles/sentinel.json";
            const string rules = "config/shared.toml", script = "kubejs/client_scripts/display.js";
            const string oldMod = "mods/sample-v1.jar", newMod = "mods/sample-v2.jar";
            Put(source, controls, "creator's controls");
            Put(source, cache, "absent from release");
            Put(source, "config/render-client.toml", "creator's personal graphics");
            Put(source, "saves/World/level.dat", "creator's world");
            Put(source, oldMod, "synthetic mod v1");
            Put(source, rules, "rounds=3");
            Put(source, script, "// sample only");
            Put(game, controls, "player's controls");
            Put(game, cache, "player's cache");
            Put(game, "mods/extra.jar", "player's private mod");
            Put(game, "saves/World/level.dat", "player's world");

            var publisher = Profiles.Discover(Path.Combine(root, "cf")).Single();
            var player = Profiles.Discover(Path.Combine(root, "prism")).Single();
            var other = Profiles.Inspect(modrinth);
            Check(publisher.Launcher == "CurseForge" && player.Launcher == "Prism" &&
                player.Root == game && other.Launcher == "Modrinth", "read three synthetic profiles");

            Release Publish(int version, string jar, out string folder)
            {
                var previous = Publisher.Previous(creator, publisher);
                var selection = Publisher.Restore(Profiles.Inventory(publisher), previous.Last);
                var payload = selection.Single(f => f.Path == jar);
                Check(!payload.Bundle, "mod bundling requires explicit consent");
                if (version == 1)
                {
                    Check(previous.Last == null && selection.Count == 3, "only shareable files are candidates");
                    Check(payload.Include && selection.Count(f => f.Include) == 1, "configs and scripts are opt-in");
                    foreach (var row in selection) row.Include = true;
                }
                else
                {
                    Check(previous.Last.Version == 1 && selection.Single(f => f.Path == rules).Include &&
                        selection.Single(f => f.Path == script).Include, "selections restored after restart");
                    Check(!selection.Single(f => f.Path == "config/unrelated.toml").Include,
                        "new config requires explicit inclusion");
                }
                payload.Include = payload.Bundle = true; // Only our synthetic fixture bytes.
                var manifest = Publisher.Prepare(publisher, "hilltop", "Hilltop", "Demo", version,
                    "Local release " + version, selection, CancellationToken.None);
                if (version == 2)
                {
                    var changes = Publisher.Describe(manifest, previous.Last);
                    Check(new[] { "Add", "Remove", "Update", "Keep" }.All(op =>
                        changes.Count(line => line.StartsWith(op, StringComparison.Ordinal)) == 1),
                        "publisher review distinguishes four file operations");
                    var items = Publisher.DescribeItems(manifest, previous.Last);
                    Check(items.Count == 4 && new[] { "Add", "Remove", "Update", "Keep" }.All(op =>
                        items.Count(item => item.Kind == op) == 1 && items.Any(item => item.Kind == op && item.Path != null && item.Line != null)),
                        "publisher review items distinguish four file operations");
                }
                folder = Publisher.Export(creator, publisher, manifest, exports, CancellationToken.None);
                Publisher.Save(creator, publisher, manifest, "");
                var release = Signing.Open(Path.Combine(folder, "pack.json"));
                Check(release.Manifest.Version == version && release.Manifest.Files.Count == 3,
                    "verified envelope contains the selected release");
                var expected = release.Manifest.Files.Select(f => f.AssetName).Concat(new[] { "pack.json" }).OrderBy(n => n);
                Check(Directory.GetFileSystemEntries(folder).Select(Path.GetFileName).OrderBy(n => n).SequenceEqual(expected),
                    "export folder contains only signed manifest and selected assets");
                return release;
            }

            var v1 = Publish(1, oldMod, out var first);
            var firstInstall = Sync.Preview(subscriber, player, v1);
            Check(firstInstall.Conflicts == 0 && firstInstall.Downloads.Count == 3, "v1 download preview");
            Sync.Apply(subscriber, player, v1, firstInstall, (f, p) => PlayerFiles.Local(first, f, p), null);
            Check(Sync.Linked(subscriber, player) && Read(game, oldMod) == "synthetic mod v1" &&
                Read(game, rules) == "rounds=3" && Read(game, script) == "// sample only", "v1 applied to Prism");
            Check(!Sync.Linked(subscriber, other) && Directory.EnumerateFileSystemEntries(modrinth).Count() == 1,
                "unlinked profile received no files");

            File.Delete(Path.Combine(source, oldMod));
            Put(source, newMod, "synthetic mod v2");
            Put(source, rules, "rounds=5");
            Put(source, "config/unrelated.toml", "local");
            var v2 = Publish(2, newMod, out var second);
            Check(v2.Fingerprint == v1.Fingerprint && v2.Digest != v1.Digest, "publisher identity persisted across releases");
            player = Profiles.Inspect(game);
            var update = Sync.Preview(subscriber, player, v2);
            Check(update.Changes == 3 && update.Downloads.Count == 2, "incremental plan after reopening game profile");
            var fetched = new List<string>();
            Sync.Apply(subscriber, player, v2, update, (file, path) =>
            {
                fetched.Add(file.Path);
                PlayerFiles.Local(second, file, path);
            }, null);
            Check(fetched.Count == 2 && fetched.Contains(newMod) && fetched.Contains(rules), "unchanged script reused");
            Check(!File.Exists(Path.Combine(game, oldMod)) && Read(game, newMod) == "synthetic mod v2" &&
                Read(game, rules) == "rounds=5" && !File.Exists(Path.Combine(game, "config/unrelated.toml")),
                "upgraded mod and selected configuration only");
            Check(Sync.Preview(subscriber, player, v2).Changes == 0, "v2 is idempotent");
            Sync.Unlink(subscriber, player);
            Check(!Sync.Linked(subscriber, player) && Read(game, newMod) == "synthetic mod v2",
                "unlink keeps installed data");
            Check(Read(game, controls) == "player's controls" && Read(game, cache) == "player's cache" &&
                Read(game, "mods/extra.jar") == "player's private mod" && Read(game, "saves/World/level.dat") == "player's world",
                "player sentinels survived the full lifecycle");

            // A new player needs only the current release, never the publisher's files or older versions.
            var latest = Signing.Open(Path.Combine(second, "pack.json"));
            Sync.Apply(subscriber, other, latest, Sync.Preview(subscriber, other, latest),
                (file, path) => PlayerFiles.Local(second, file, path), null);
            Check(Read(modrinth, newMod) == "synthetic mod v2" && Read(modrinth, rules) == "rounds=5" &&
                Read(modrinth, script) == "// sample only" && !File.Exists(Path.Combine(modrinth, oldMod)),
                "direct v2 installation into a new Modrinth profile");
            Check(Read(source, "minecraftinstance.json") == cfData && Read(prism, "mmc-pack.json") == prismData &&
                Read(modrinth, "profile.json") == modData && Read(source, cache) == "absent from release",
                "launcher metadata and creator cache preserved");
            Console.WriteLine("Cross-launcher integration checks passed: " + checks);
        }
    }
}
