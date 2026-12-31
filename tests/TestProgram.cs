using System;
using System.IO;
using System.Threading.Tasks;

namespace ModLink
{
    internal static class TestProgram
    {
        [STAThread]
        public static int Main()
        {
            var bin=Path.GetFullPath(AppDomain.CurrentDomain.BaseDirectory);
            var run=Path.Combine(bin,"check-"+Guid.NewGuid().ToString("N").Substring(0,8));
            string Folder(string name)=>Directory.CreateDirectory(Path.Combine(run,name)).FullName;
            try
            {
                Policy.RejectLinks(bin);
                CoreTests.Run(Folder("core"));
                ProfileTests.Run(Folder("profiles"));
                SyncTests.Run(Folder("sync"));
                GitHubTests.Run(Folder("github"));
                IntegrationTests.Run(Folder("release"));
                AssetBlockTests.Run(Folder("blocks"));
                DesktopTests.Run(Folder("desktop"));
                Console.WriteLine("All suites passed.");
                return 0;
            }
            catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
            finally
            {
                if(Directory.Exists(run)&&Path.GetDirectoryName(run).TrimEnd('\\')==bin.TrimEnd('\\') &&
                   Path.GetFileName(run).StartsWith("check-",StringComparison.Ordinal))Directory.Delete(run,true);
            }
        }
    }
}
