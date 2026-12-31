using System;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace ModLink
{
    // A running Windows image can be renamed, but its old bytes remain in use
    // until exit. Keep a receipt so only the new build can retire that backup.
    internal sealed class AppUpdateInstaller
    {
        readonly string exe, receipt, original;
        readonly Version running;

        internal AppUpdateInstaller(string exePath, Version runningVersion)
        {
            Require(Regex.IsMatch(exePath ?? "", @"\A[A-Za-z]:[\\/][^:]+\.exe\z", RegexOptions.IgnoreCase));
            exe = Path.GetFullPath(exePath);
            Require(new DriveInfo(Path.GetPathRoot(exe)).DriveType != DriveType.Network);
            receipt = exe + ".modlink-update";
            running = Normalize(runningVersion);
            original = Inspect(exe, running);
        }

        static void Require(bool condition)
        {
            if (!condition) throw new InvalidDataException("The ModLink executable or update files changed. Restart ModLink and try again.");
        }

        static Version Normalize(Version version)
        {
            Require(version != null && version.Build >= 0 && version.Revision <= 0);
            return new Version(version.Major, version.Minor, version.Build);
        }

        static string Inspect(string path, Version expected)
        {
            Policy.RejectLinks(path);
            using var file = File.OpenRead(path);
            Require(file.Length > 0 && file.Length <= 8 * 1024 * 1024);
            var assembly = AssemblyName.GetAssemblyName(path);
            Require(assembly.Name == "ModLink" && Normalize(assembly.Version) == expected);
            return Files.Hash(path);
        }

        FileStream Acquire()
        {
            Policy.RejectLinks(exe);
            Policy.RejectLinks(receipt);
            string gate = receipt + ".lock";
            Policy.RejectLinks(gate);
            return new FileStream(gate, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.DeleteOnClose);
        }

        static void Create(string path, byte[] data)
        {
            bool created = false;
            try
            {
                using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                created = true;
                output.Write(data, 0, data.Length);
                output.Flush(true);
            }
            catch
            {
                if (created) File.Delete(path);
                throw;
            }
        }

        internal void Install(AppUpdate update)
        {
            var next = Normalize(update?.Version);
            Require(next > running && update.Executable != null);
            string digest = Files.Digest(update.Executable);
            Require(digest != original);
            using var gate = Acquire();
            Require(Inspect(exe, running) == original);
            if ((File.GetAttributes(exe) & FileAttributes.ReadOnly) != 0)
                throw new IOException("Move ModLink to a writable folder to enable app updates.");
            if (File.Exists(receipt))
                throw new IOException("Close other ModLink windows and restart before updating again.");

            string id = Guid.NewGuid().ToString("N");
            string stage = exe + "." + id + ".new", backup = exe + "." + id + ".previous";
            string record = id + original + digest;
            Create(receipt, Encoding.ASCII.GetBytes(record));
            try
            {
                Create(stage, update.Executable);
                Require(Inspect(stage, next) == digest && Inspect(exe, running) == original);
                Policy.RejectLinks(backup);
                Require(!File.Exists(backup) && !Directory.Exists(backup));
                // Both files are siblings. Close every stage handle before ReplaceFile.
                File.Replace(stage, exe, backup);
                Require(Inspect(exe, next) == digest && Inspect(backup, running) == original);
            }
            catch
            {
                Policy.RejectLinks(exe);
                if (!File.Exists(exe) && File.Exists(backup) && Inspect(backup, running) == original)
                    File.Move(backup, exe);
                Retire();
                throw;
            }
        }

        internal void Cleanup()
        {
            try
            {
                if (!File.Exists(receipt)) return;
                using var gate = Acquire();
                Retire();
            }
            // A previous copy may still be running. Try again on a later launch.
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException ||
                                      e is InvalidDataException || e is BadImageFormatException) { }
        }

        void Retire()
        {
            using (var input = File.OpenRead(receipt))
            {
                if (input.Length != 160) return;
                using var reader = new BinaryReader(input);
                string data = Encoding.ASCII.GetString(reader.ReadBytes(160));
                if (!Regex.IsMatch(data, @"\A[0-9a-f]{160}\z") || Inspect(exe, running) != original) return;
                string prefix = exe + "." + data.Substring(0, 32);
                string before = data.Substring(32, 64), after = data.Substring(96, 64);
                // If interrupted before replacement the only disposable file is the stage.
                if (original != after && original != before) return;
                bool installed = original == after;
                string obsolete = prefix + (installed ? ".previous" : ".new");
                if (File.Exists(prefix + (installed ? ".new" : ".previous"))) return;
                Policy.RejectLinks(obsolete);
                if (File.Exists(obsolete))
                {
                    if (new FileInfo(obsolete).Length > 8 * 1024 * 1024 ||
                        Files.Hash(obsolete) != (installed ? before : after)) return;
                    File.Delete(obsolete);
                }
            }
            File.Delete(receipt);
        }
    }
}
