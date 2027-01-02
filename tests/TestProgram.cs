using System;
using System.IO;
using System.Linq;

namespace ModLink
{
    internal static class TestProgram
    {
        [STAThread]
        public static int Main(string[] args)
        {
            var bin=Path.GetFullPath(AppDomain.CurrentDomain.BaseDirectory);
            // Leave room under MAX_PATH for both SHA-256 keys in publisher approvals.
            var run=Path.Combine(bin,"check-"+Guid.NewGuid().ToString("N").Substring(0,16));
            string Folder(string name)=>Directory.CreateDirectory(Path.Combine(run,name)).FullName;
            try
            {
                Policy.RejectLinks(bin);
                if(args.Length!=0)
                {
                    if(args.Length==1 && (args[0]=="--verify-update" || args[0]=="--verify-published-update"))
                    {
                        UpdateFeedTests.VerifyRelease(bin,args[0]=="--verify-published-update");
                        return 0;
                    }
                    if(args.Length<2 || args[0]!="--rehearse") throw new ArgumentException("Use --rehearse and a source profile.");
                    PackRehearsal.Run(bin,run,args[1],args.Skip(2).ToArray());
                    return 0;
                }
                CoreTests.Run(Folder("core"));
                PublishRulesTests.Run(Folder("pr"));
                ProfileTests.Run(Folder("profiles"));
                DistributionTests.Run(Folder("distribution"));
                CurseForgeRecoveryTests.Run(Folder("recovery"));
                CurseForgeTemporaryTests.Run(Folder("ct"));
                CurseForgeHandoffTests.Run(Folder("handoff"));
                SyncTests.Run(Folder("sync"));
                GitHubTests.Run(Folder("github"));
                IntegrationTests.Run(Folder("release"));
                AssetBlockTests.Run(Folder("blocks"));
                UpdateFeedTests.Run(Folder("feed"));
                AppUpdateInstallerTests.Run(Folder("app"));
                DesktopTests.Run(Folder("desktop"));
                Console.WriteLine("All suites passed.");
                return 0;
            }
            catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
            finally
            {
                if(Directory.Exists(run)&&Path.GetDirectoryName(run).TrimEnd('\\')==bin.TrimEnd('\\') &&
                   Path.GetFileName(run).StartsWith("check-",StringComparison.Ordinal))
                {
                    Policy.RejectLinks(run);
                    Directory.Delete(run,true);
                }
            }
        }
    }
}
