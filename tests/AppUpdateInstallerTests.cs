using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;

namespace ModLink
{
    internal static class AppUpdateInstallerTests
    {
        // Synthetic old assembly. Only read the real build as a candidate, never run it.
        static void MakeOld(string folder)
        {
            var name = new AssemblyName("ModLink") { Version = new Version(0, 0, 1, 0) };
            var assembly = AppDomain.CurrentDomain.DefineDynamicAssembly(name, AssemblyBuilderAccess.Save, folder);
            var module = assembly.DefineDynamicModule("Fixture", "ModLink.exe");
            module.DefineType("Fixture", TypeAttributes.Public).CreateType();
            assembly.Save("ModLink.exe");
        }

        internal static void Run(string root)
        {
            int n = 0;
            void Check(bool ok, string label)
            {
                if (!ok) throw new Exception("App updater: " + label);
                n++;
            }
            void Reject(Action action, string label)
            {
                try { action(); }
                catch (Exception e) when (e is IOException || e is InvalidDataException ||
                                          e is UnauthorizedAccessException || e is BadImageFormatException) { n++; return; }
                throw new Exception("App updater accepted " + label);
            }

            string exe = Path.Combine(root, "ModLink.exe");
            string package = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ModLink.exe");
            var v = AssemblyName.GetAssemblyName(package).Version;
            var next = new Version(v.Major, v.Minor, v.Build);
            var candidate = new AppUpdate { Version = next, Executable = File.ReadAllBytes(package) };
            MakeOld(root);
            var old = new Version(0, 0, 1);
            byte[] initial = File.ReadAllBytes(exe);
            var installer = new AppUpdateInstaller(exe, old);
            Reject(() => new AppUpdateInstaller(@"\\host\share\ModLink.exe", old), "network path");
            Reject(() => new AppUpdateInstaller(exe, next), "wrong installed version");
            Reject(() => new AppUpdateInstaller(Assembly.GetExecutingAssembly().Location, v), "other application");
            Reject(() => installer.Install(new AppUpdate { Version = old, Executable = initial }), "same version");
            Reject(() => installer.Install(new AppUpdate { Version = new Version(0,0,0), Executable = initial }), "downgrade");
            Reject(() => installer.Install(new AppUpdate { Version = next, Executable = initial }), "mislabeled version");
            Reject(() => installer.Install(new AppUpdate { Version = next, Executable = File.ReadAllBytes(Assembly.GetExecutingAssembly().Location) }), "wrong app");
            Reject(() => installer.Install(new AppUpdate { Version = next, Executable = new byte[4] }), "invalid image");
            File.AppendAllText(exe, "changed");
            Reject(() => installer.Install(candidate), "replaced target with same version");
            File.WriteAllBytes(exe, initial);
            File.SetAttributes(exe, FileAttributes.ReadOnly);
            try { Reject(() => installer.Install(candidate), "read-only file"); }
            finally { File.SetAttributes(exe, FileAttributes.Normal); }
            using (File.OpenRead(exe)) Reject(() => installer.Install(candidate), "busy target");
            Check(File.ReadAllBytes(exe).SequenceEqual(initial) && Directory.GetFiles(root).Length == 1, "failed update changed folder");

            string receipt = exe + ".modlink-update";
            File.WriteAllText(receipt, "unrelated");
            installer.Cleanup();
            Reject(() => installer.Install(candidate), "existing receipt");
            Check(File.ReadAllText(receipt) == "unrelated", "unrelated receipt touched");
            File.Delete(receipt);
            string neighbor = exe + "." + Guid.NewGuid().ToString("N") + ".previous";
            File.WriteAllBytes(neighbor, initial);
            installer.Install(candidate);
            Check(Files.Hash(exe) == Files.Digest(candidate.Executable), "installed bytes");
            string backup = Directory.GetFiles(root, "*.previous").Single(f => f != neighbor);
            Check(File.ReadAllBytes(backup).SequenceEqual(initial), "backup bytes");
            installer.Cleanup();
            Reject(() => installer.Install(candidate), "stale running process");
            var updated = new AppUpdateInstaller(exe, v);
            using (File.OpenRead(backup)) updated.Cleanup();
            Check(File.Exists(backup) && File.Exists(receipt), "busy backup lost");
            File.AppendAllText(backup, "changed");
            updated.Cleanup();
            Check(File.Exists(backup) && File.Exists(receipt), "changed backup touched");
            File.WriteAllBytes(backup, initial);
            updated.Cleanup();
            updated.Cleanup();
            Check(!File.Exists(backup) && !File.Exists(receipt) && File.Exists(neighbor), "imprecise cleanup");
            Check(Files.Hash(exe) == Files.Digest(candidate.Executable), "cleanup changed app");
            Console.WriteLine("App installer checks passed: " + n);
        }
    }
}
