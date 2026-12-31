using System;
using System.IO;
using System.Linq;
using System.Threading;

namespace ModLink
{
    internal static class AssetBlockTests
    {
        public static void Run(string root)
        {
            int checks=0;
            void Check(bool ok,string name) { if(!ok)throw new Exception("Compressed assets: "+name);checks++; }
            void Reject(Action action,string name)
            {
                try { action(); } catch(InvalidDataException) { checks++;return; }
                throw new Exception("Expected rejection: "+name);
            }
            string source=Directory.CreateDirectory(Path.Combine(root,"src")).FullName;
            string target=Directory.CreateDirectory(Path.Combine(root,"player")).FullName;
            var p=Profiles.Custom(source);p.Minecraft="1.21";p.Loader="fabric";p.LoaderVersion="0.16.0";
            var client=Profiles.Custom(target);client.Minecraft=p.Minecraft;client.Loader=p.Loader;client.LoaderVersion=p.LoaderVersion;
            var cfg=Directory.CreateDirectory(Path.Combine(source,"config")).FullName;
            for(int i=0;i<1025;i++)File.WriteAllText(Path.Combine(cfg,$"item-{i:0000}.txt"),"test "+i);
            File.WriteAllText(Path.Combine(cfg,"duplicate.txt"),"test 900");
            File.WriteAllText(Path.Combine(cfg,"empty.txt"),"");
            var choices=Publisher.Restore(Profiles.Inventory(p),null);
            choices.ForEach(c=>c.Include=true);
            var pack=Publisher.Prepare(p,"synthetic","Test","Tester",1,"",choices,CancellationToken.None);
            var folder=Publisher.Export(root,p,pack,root,CancellationToken.None);
            var signed=Signing.Open(Path.Combine(folder,"pack.json"));
            var m=signed.Manifest;
            Check(m.Files.Count==1027 && m.Format==2 && m.Blocks.Count==5,"large inventory fits a small number of assets");
            Check(AssetBlocks.Physical(m).Count==5 && Directory.GetFiles(folder).Length==6,"only grouped data and signed manifest");
            Check(AssetBlocks.Physical(m).All(f=>Files.Hash(Path.Combine(folder,f.AssetName))==f.Sha256),"group digests verified");
            Manifest Mutate()=>Json.Decode<Manifest>(Json.Encode(m));
            var invalid=Mutate();invalid.Blocks[0].Members[0]=int.MaxValue;
            Reject(()=>Policy.Validate(invalid),"member index");
            invalid=Mutate();invalid.Blocks[0].Members[0]=invalid.Blocks[1].Members[0];
            Reject(()=>Policy.Validate(invalid),"duplicate grouped bytes");
            invalid=Mutate();invalid.Blocks[0].Size=Policy.MaxFile;
            Reject(()=>Policy.Validate(invalid),"compressed limit");
            invalid=Mutate();invalid.Files[invalid.Blocks[0].Members[0]].Size=Policy.MaxFile;
            Reject(()=>Policy.Validate(invalid),"expanded limit");
            invalid=Mutate();invalid.Files[invalid.Blocks[0].Members[0]].Source="manual";
            Reject(()=>Policy.Validate(invalid),"grouping an external file");
            invalid=Mutate();invalid.Format=1;
            Reject(()=>Policy.Validate(invalid),"unexpected group metadata");
            var plan=Sync.Preview(root,client,signed);
            Check(AssetBlocks.TransferSize(m,plan.Downloads)==AssetBlocks.Physical(m).Sum(a=>a.Size),"accurate transfer size");
            Reject(()=>Sync.Apply(root,client,signed,plan,(f,d)=>File.WriteAllBytes(d,new byte[f.Size]),null),"corrupt transfer");
            Check(!Directory.EnumerateFileSystemEntries(target).Any() && !Sync.Linked(root,client),"failure leaves no staged data or installed files");
            int transfers=0;
            void Fetch(PackFile f,string dest){transfers++;PlayerFiles.Local(folder,f,dest);}
            invalid=Mutate();invalid.Blocks[0].Members.Reverse();
            var reordered=Signing.Verify(Signing.Sign(root,invalid));
            Reject(()=>Sync.Apply(root,client,reordered,Sync.Preview(root,client,reordered),Fetch,null),"member hash mismatch");
            transfers=0;Sync.Apply(root,client,signed,plan,Fetch,null);
            Check(transfers==5 && Sync.Preview(root,client,signed).Changes==0,"one download per block and clean repeat");
            Check(File.ReadAllText(Path.Combine(target,"config","duplicate.txt"))=="test 900","duplicate bytes restored");
            var sample=Path.Combine(target,"config","item-0042.txt");
            File.Delete(sample);
            var repair=Sync.Preview(root,client,signed);
            Check(repair.Downloads.Count==1 && AssetBlocks.TransferSize(m,repair.Downloads)<AssetBlocks.TransferSize(m,plan.Downloads),"one group for repair");
            transfers=0;Sync.Apply(root,client,signed,repair,Fetch,null);
            Check(transfers==1 && File.ReadAllText(sample)=="test 42","repair only missing file");
            Console.WriteLine("Compressed asset checks passed: "+checks);
        }
    }
}
