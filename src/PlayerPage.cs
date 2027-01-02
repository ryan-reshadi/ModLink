using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace ModLink
{
    internal sealed partial class Desktop
    {
        string pendingInvite;
        static readonly string InviteTitle="GitHub invite or local pack.json";
        internal void Player(bool fresh=false,string backupDirectory=null)
        {
            var p=fresh?null:current?.Profile;
            bool missing=p!=null && !Directory.Exists(p.Root);
            Begin("Player",p?.Name??"Play together",p==null?
                "Link your existing Minecraft profile, or start with a pack invite from a friend.":Details(p));
            if(missing)
            {
                Add(Box(Text("This game folder is missing.",17,Gold,true),Text(p.Root),
                    Text("Update checks are paused. Add the profile from its new game folder, or forget the old profile. Installed game files stay in place.")));
                Add(Row(Btn("Add profile",AddProfile,true),Btn("Forget profile",Forget)));
                return;
            }
            if(p==null)Add(Landscape());
            if(backupDirectory!=null)
            {
                Add(Box(Text("Original files backed up",16,Mint,true),Text(backupDirectory,13),
                    Row(Btn("Open backup folder",()=>{
                        Policy.RejectLinks(backupDirectory);
                        if(!Directory.Exists(backupDirectory))throw new DirectoryNotFoundException("This backup folder is missing.");
                        Process.Start(new ProcessStartInfo(backupDirectory){UseShellExecute=true})?.Dispose();
                    }))));
            }
            var invite=Field(InviteTitle,fresh?"":pendingInvite??current?.Invite);
            invite.Margin=new Thickness(0);
            AutomationProperties.SetHelpText(invite,"Enter a public pack invite such as lantern-friends/lantern-lake, or browse to the pack.json file in a release folder.");
            var inviteBox=Placeholder(invite,"For example: lantern-friends/lantern-lake");
            pendingInvite=null;
            var open=Btn("Browse…",()=>{
                var picker=new OpenFileDialog{Title="Choose the signed release file",Filter="ModLink pack (pack.json)|pack.json|JSON files|*.json"};
                if(picker.ShowDialog(Window)==true)invite.Text=picker.FileName;
            });
            var path=new DockPanel();
            DockPanel.SetDock(open,Dock.Right);open.Margin=new Thickness(8,0,0,10);path.Children.Add(open);path.Children.Add(inviteBox);
            var check=AsyncBtn(p==null?"Preview invite":"Check for updates","Verifying signed release…",
                async token=>await ReviewInvite(invite.Text.Trim(),token,p==null),true);
            invite.KeyDown+=(_,args)=>{ if(args.Key==System.Windows.Input.Key.Enter)check.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); };
            Add(Box(Text(InviteTitle,16,White,true),Text("Enter an invite such as lantern-friends/lantern-lake for a public pack, or browse to the pack.json in a release folder.",13),
                path,Row(check,p==null?Btn("Choose profile",()=>{pendingInvite=invite.Text.Trim();AddProfile();}):Btn("Open launcher",()=>Launch(p)))));
            if(p==null)
            {
                Add(Text("Use your launcher",17,White,true));
                Add(Text("Use CurseForge, Prism Launcher, Modrinth or a custom game folder. Personal settings, keybinds, worlds and caches stay on your PC."));
                Add(Row(Btn("Share your own pack",Creator)));
            }
            else
            {
                Add(Text("Local profile",16,White,true));
                Add(Text(p.Root,13));
                Add(Row(Btn("Switch or add",AddProfile),Btn("Recover interrupted update",()=>{
                    if(!Confirm("Close Minecraft before recovering this profile. Continue?"))return;
                    var verified=Recheck(p);
                    Sync.Recover(state,verified);Status("Recovery check complete.");
                }),Btn("Unlink",Forget)));
                Add(Text("Checks only this profile on request. Use the same invite to repair missing files.",13));
            }
        }

        void Forget()
        {
            if(!Confirm("Unlink this profile and forget its publisher key? Your game files and saves stay in place."))return;
            Sync.Unlink(state,current.Profile);
            prefs.Library.Remove(current);
            current=prefs.Library.FirstOrDefault();pendingInvite=null;Save();Player();
        }

        void Launch(Profile p)
        {
            Status(Profiles.Launch(Recheck(p))?"Launcher opened. Select Play if needed.":"Open "+p.Launcher+" and press Play on "+p.Name+".");
        }

        void OfferCurseForge(Manifest m)
        {
            int covered=CurseForgeImport.Count(m);
            if(covered==0)return;
            var mods=m.Files.Where(f=>f.Path.StartsWith("mods/",StringComparison.OrdinalIgnoreCase)).ToList();
            int bundled=mods.Count(f=>f.Source=="asset");
            int automatic=mods.Count(f=>f.CurseForge==null && f.Source=="modrinth");
            int manual=mods.Count(f=>f.CurseForge==null && f.Source=="manual");
            string breakdown=covered+" via CurseForge  ·  "+bundled+" bundled"+
                (automatic>0 ? "  ·  "+automatic+" via Modrinth" : "")+"  ·  "+manual+" manual";
            Add(Box(Text("New CurseForge profile  ·  "+Format.Count(mods.Count,"mod")+" total",16,White,true),
                Text(breakdown,14,Mint,true),
                Text("Verify the publisher, then import this ZIP in CurseForge. It lists mod IDs only. Before playing, select the new profile in ModLink and check for updates to verify the mods and install the remaining files.",13),
                Row(Btn("Save CurseForge ZIP",()=>{
                    var save=new SaveFileDialog{Title="Save first-install references",Filter="CurseForge import (*.zip)|*.zip",
                        FileName=m.PackId+"-v"+m.Version+"-curseforge.zip",DefaultExt=".zip",AddExtension=true};
                    if(save.ShowDialog(Window)!=true)return;
                    CurseForgeImport.Save(m,save.FileName);
                    Status("ZIP saved. Use it once for a new profile. Keep using ModLink for updates.");
                }))));
        }

        internal static Dictionary<string,string> MatchModsFolder(string folder,IEnumerable<PackFile> missing,CancellationToken token)
        {
            if(!Path.IsPathRooted(folder) || folder.StartsWith(@"\\"))
                throw new IOException("Select a local mods folder.");
            Policy.RejectLinks(folder);
            var jars=Directory.EnumerateFiles(folder,"*.jar",SearchOption.TopDirectoryOnly)
                .Where(path=>Path.GetExtension(path).Equals(".jar",StringComparison.OrdinalIgnoreCase));
            return PlayerFiles.Match(jars,missing.Where(f=>f.Source=="manual" &&
                f.Path.StartsWith("mods/",StringComparison.OrdinalIgnoreCase)),token);
        }

        internal async Task ReviewInvite(string source,CancellationToken token,bool previewOnly=false)
        {
            if(Blank(source))throw new InvalidOperationException("Enter an invite such as lantern-friends/lantern-lake, or choose a local pack.json.");
            Profile p=previewOnly||current==null?null:Recheck(current.Profile);
            bool local=Path.IsPathRooted(source);
            if(local && !System.Text.RegularExpressions.Regex.IsMatch(source,@"^[a-zA-Z]:[\\/]"))
                throw new InvalidOperationException("Choose a pack.json on a local drive, or enter an invite such as lantern-friends/lantern-lake.");
            var release=local ? await Task.Run(()=>Signing.Open(source),token) :
                Signing.Verify(await git.ReadManifestAsync(source,token));
            token.ThrowIfCancellationRequested();
            var m=release.Manifest;
            if(p==null)
            {
                pendingInvite=source;
                Begin("Player",m.Name,"Release "+m.Version+" from "+m.Publisher);
                Add(Box(Text("Choose a compatible profile",18,White,true),
                    Text("Minecraft "+m.Minecraft+"   ·   "+m.Loader+" "+m.LoaderVersion,16,Mint,true),
                    Text("Publisher key  ·  "+release.Fingerprint,12),
                    Text("Use an existing editable profile or create a custom one with these versions in your launcher. Then select its game folder and check for updates."),
                    Row(Btn("Choose profile",AddProfile,true),Btn("Cancel",()=>{pendingInvite=null;Player();}))));
                OfferCurseForge(m);
                return;
            }
            var initial=await Task.Run(()=>Sync.Preview(state,p,release),token);
            token.ThrowIfCancellationRequested();
            var supplied=await Task.Run(()=>CurseForgeCache.Find(state,m,initial.Downloads,token),token);
            var originalsByPath=m.Files.Where(f=>f.Source=="manual").ToDictionary(f=>f.Path);
            bool supportsImport=CurseForgeImport.Count(m)>0;
            ReviewItem DisplaySource(ReviewItem item)
            {
                if(item.Detail!="manual download" || !originalsByPath.TryGetValue(item.Path,out var file))return item;
                string detail=supplied.ContainsKey(file.Sha256) ? "matched original" :
                    supportsImport && file.CurseForge!=null ? "CurseForge import" : item.Detail;
                return new ReviewItem { Kind=item.Kind,Path=item.Path,Detail=detail };
            }
            void ShowPlan(SyncPlan plan)
            {
                Begin("Player",m.Name,"Release "+m.Version+"  ·  "+m.Publisher+"   →   "+p.Name+" ("+p.Launcher+")");
                if(!Blank(m.Notes))Add(Text(m.Notes,14,White));
                var summary=plan.Conflicts>0?Format.Count(plan.Conflicts,"conflict")+" to resolve":
                    plan.Changes==0?"All files match":"Review "+Format.Count(plan.Changes,"change")+"  ·  "+Format.Bytes(AssetBlocks.TransferSize(m,plan.Downloads))+" to prepare";
                bool replacing=plan.Overwrites>0;
                var originals=Format.Count(plan.Overwrites,"local file");
                Add(Text(summary,18,plan.Conflicts==0?Mint:Gold,true));
                if(plan.CanOverwrite)
                    Add(Text("These files differ from the pack. Review them first. You can keep them or replace them with the publisher’s copies. Nothing has changed.",14));
                else if(plan.Conflicts>0)
                    Add(Text("Some conflicts need manual review. Check for duplicate mods or edited files the pack would remove, then check again. Nothing has changed.",14,Gold));
                else if(replacing)
                    Add(Text("ModLink will back up "+originals+" before replacing them with the publisher’s copies. This choice applies once.",14,Gold,true));
                var rows=plan.Review.OrderBy(i=>i.Kind=="Conflict"?0:i.Kind=="Overwrite"?1:2);
                Add(ReviewList(rows.Select(DisplaySource),155,"Changes for this profile"));
                var missing=plan.Downloads.Where(f=>f.Source=="manual"&&!supplied.ContainsKey(f.Sha256)).ToList();
                if(missing.Count>0 && plan.Conflicts==0)
                {
                    void Supply(Dictionary<string,string> matches,bool automatic=false)
                    {
                        foreach(var pair in matches)supplied[pair.Key]=pair.Value;
                        ShowPlan(plan);
                        string next=automatic?" verified. Review the changes to continue.":" selected. Keep the originals available until installation finishes.";
                        Status(matches.Count==0?"No matching files found. Use the exact original from each author.":Format.Count(matches.Count,"matching file")+next,matches.Count==0);
                    }
                    int importable=CurseForgeImport.CountMissing(m,missing);
                    if(importable>0)
                    {
                        bool handoff=CurseForgeHandoff.Supported(p);
                        if(handoff)
                        {
                            Add(Box(Text("Get "+Format.Count(importable,"missing mod")+" through CurseForge",16,White,true),
                                Text("ModLink checks your other CurseForge profiles and downloads first. It saves verified downloads locally and removes the temporary profile when safe.",13),
                                Text("Continue only if you trust this publisher. The English CurseForge Windows app and file picker may briefly take focus. Let ModLink handle the picker. Review any launcher prompts yourself.",13),
                                Row(AsyncBtn("Get through CurseForge","Checking your CurseForge mods…",async ct=>{
                                    var selected=Recheck(p);
                                    string kept=null;
                                    var found=await CurseForgeHandoff.FetchAsync(state,selected,m,missing,
                                        message=>Status(message),ct,importMissing,retained:name=>kept=name);
                                    ct.ThrowIfCancellationRequested();
                                    Supply(found,automatic:true);
                                    if(kept!=null)
                                        Status("Files matched. Kept "+kept+" because cleanup could not be verified. Leave it until installation finishes.",true);
                                    if(found.Count<importable)
                                        Status("Matched "+found.Count+" of "+importable+". Check CurseForge for pending downloads or prompts, then retry or choose Use mods folder.",true);
                                },true))));
                        }
                        Add(Box(Text(handoff?"Import manually instead":"Get "+Format.Count(importable,"missing mod")+" through CurseForge",16,White,true),
                            Text("Save the ZIP and import it as a temporary profile in CurseForge. When downloads finish, select that profile’s mods folder below. ModLink uses only exact matches. Keep the folder until your original profile finishes updating.",13),
                            Row(Btn("Save missing mods ZIP…",()=>{
                                var save=new SaveFileDialog{Title="Save missing mod references",Filter="CurseForge import (*.zip)|*.zip",
                                    FileName=m.PackId+"-v"+m.Version+"-missing-mods.zip",DefaultExt=".zip",AddExtension=true};
                                if(save.ShowDialog(Window)!=true)return;
                                CurseForgeImport.SaveMissing(m,save.FileName,missing);
                                Status("Import the ZIP in CurseForge, then use its mods folder here.");
                            }),AsyncBtn("Use mods folder…","Checking downloaded mods…",async ct=>{
                                string folder=Folder("Choose the mods folder containing the downloaded JARs");
                                if(folder==null)return;
                                Supply(await Task.Run(()=>MatchModsFolder(folder,missing,ct),ct));
                            }))));
                    }
                    var select=Lines(missing.Select(f=>f.Path),87,"Original files to supply");select.SelectedIndex=0;
                    Add(Box(Text((importable==missing.Count?"Or supply ":"Supply ")+Format.Count(missing.Count,"original file"),16,Gold,true),
                        Text("Choose a file to visit its official page, or locate one or more downloads. Only exact file matches will be used.",13),
                        select,Row(Btn("Open selected page",()=>{
                            if(select.SelectedIndex<0)return;
                            string url=missing[select.SelectedIndex].Url;
                            if(Blank(url)||!Policy.ValidUrl("manual",url))throw new InvalidOperationException("No link supplied. Obtain the exact file from its author.");
                            OpenUrl(url);
                        }),AsyncBtn("Locate files…","Checking supplied files…",async ct=>{
                            var picker=new OpenFileDialog{Multiselect=true,Title="Select downloaded originals"};
                            if(picker.ShowDialog(Window)!=true)return;
                            var paths=picker.FileNames;
                            Supply(await Task.Run(()=>PlayerFiles.Match(paths,missing,ct),ct));
                        }))));
                }
                Add(Text("Publisher key  ·  "+release.Fingerprint,12));
                var actions=Row(Btn("Back",()=>Player()));
                if(plan.CanOverwrite)
                    actions.Children.Insert(0,AsyncBtn("Overwrite conflicts…","Checking local files…",async ct=>{
                        var checkedProfile=Recheck(p);
                        var review=await Task.Run(()=>Sync.Preview(state,checkedProfile,release,overwriteConflicts:true),ct);
                        var cached=await Task.Run(()=>CurseForgeCache.Find(state,m,review.Downloads,ct),ct);
                        foreach(var hit in cached)supplied[hit.Key]=hit.Value;
                        ct.ThrowIfCancellationRequested();
                        ShowPlan(review);
                    },true));
                if(replacing)actions.Children.Insert(0,Btn("Cancel overwrites",()=>ShowPlan(initial)));
                if(plan.Conflicts==0 && plan.Changes==0) actions.Children.Insert(0,Btn("Open launcher",()=>Launch(p),true));
                if(plan.Conflicts==0 && plan.Changes>0 && missing.Count==0)
                {
                    var trustCopy=replacing?
                        "Minecraft is closed. I trust this publisher and approve the listed changes, including permission to overwrite "+originals+" and manage adopted files.":
                        "Minecraft is closed. I trust this publisher’s mods and scripts and approve the listed changes, including future management of adopted files.";
                    var trust=Add(new CheckBox{Content=new TextBlock{Text=trustCopy,TextWrapping=TextWrapping.Wrap}});
                    AutomationProperties.SetName(trust,trustCopy);
                    var openAfter=Add(new CheckBox{Content="Open my launcher after the update"});
                    var apply=AsyncBtn(Sync.Linked(state,p)?"Apply update":"Install and link","Preparing update…",async ct=>{
                        if(trust.IsChecked!=true)throw new InvalidOperationException("Review the changes and confirm trust before continuing.");
                        var checkedProfile=Recheck(p);
                        await Task.Run(()=>Sync.Apply(state,checkedProfile,release,plan,(file,dest)=>{
                            ct.ThrowIfCancellationRequested();
                            if(file.Source=="manual") PlayerFiles.Supply(supplied[file.Sha256],file,dest);
                            else if(local && file.Source=="asset")PlayerFiles.Local(Path.GetDirectoryName(source),file,dest);
                            else git.DownloadAsync(local?"":source,m.Version,file,dest,ct).GetAwaiter().GetResult();
                            ct.ThrowIfCancellationRequested();
                        },s=>Status(s)),ct);
                        current.Invite=source;pendingInvite=null;Save();Player(backupDirectory:plan.BackupDirectory);
                        Status("Installed "+m.Name+" · release "+m.Version+(replacing?". Backed up "+originals+".":". Personal settings were preserved."));
                        if(openAfter.IsChecked==true)Launch(p);
                    },true);
                    actions.Children.Insert(0,apply);
                }
                Pin(actions);
            }
            ShowPlan(initial);
        }

        // Static, original pixel landscape. The player screen has no external artwork or trackers.
        static Border Landscape()
        {
            var drawing=new DrawingGroup();
            using(var dc=drawing.Open())
            {
                void R(double x,double y,double w,double h,Brush b)=>dc.DrawRectangle(b,null,new Rect(x,y,w,h));
                R(0,0,360,74,new LinearGradientBrush(ColorFrom("#48758A"),ColorFrom("#FBB889"),90));
                var sun=Color("#FFE8AE");
                for(int i=-13;i<=13;i++){double w=Math.Round(Math.Sqrt(181-i*i));R(262-w,27+i,2*w,1,sun);}
                var rng=new Random(72);
                for(int i=0;i<22;i++)R(rng.Next(350),rng.Next(3,29),rng.Next(3,19),1,Color("#44FFEDD8"));
                for(int j=0;j<3;j++)
                {
                    var layer=Color(new[]{"#746580","#415770","#233946"}[j]);
                    for(int i=0;i<360;i+=2)
                    {
                        double h=Math.Round(34+10*j+Math.Sin(i*.043+j*5)*8+Math.Cos(i*.117+j*2)*4+rng.Next(2));
                        R(i,h,2,75-h,layer);
                    }
                }
                var ink=Color("#122B31");
                for(int x=0;x<360;x+=5)
                {
                    double height=rng.Next(2,6)+(int)(5*Math.Pow(Math.Abs(x-224)/224d,2));
                    for(int k=0;k<height;k++)R(x-k,68-height*3+k*3,k*2+1,4,ink);
                    R(x,67,2,6,ink);
                }
                R(0,68,360,8,ink);
                R(292,36,2,36,ink);R(306,36,2,36,ink);R(288,34,24,3,ink);R(290,24,20,10,ink);
                for(int i=0;i<3;i++)R(292+6*i,26,4,5,sun);
                for(int i=0;i<6;i++)R(288+2*i,23-i,24-i*4,1,ink);
                R(300,9,1,11,ink);R(301,9,8,4,Color("#FF9172"));
            }
            var artwork=new DrawingBrush(drawing){Stretch=Stretch.Fill,ViewboxUnits=BrushMappingMode.Absolute,Viewbox=new Rect(0,0,360,76)};
            RenderOptions.SetEdgeMode(drawing,EdgeMode.Aliased);
            return new Border{Height=149,Background=artwork,CornerRadius=new CornerRadius(11),Margin=Gap(16,8)};
        }
        static System.Windows.Media.Color ColorFrom(string s)=>(System.Windows.Media.Color)ColorConverter.ConvertFromString(s);
    }
}
