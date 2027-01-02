using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;

namespace ModLink
{
    internal sealed partial class Desktop
    {
        internal void Creator()
        {
            var p=current?.Profile;
            Begin("Creator",p==null?"Share a pack":p.Name,p==null?"Choose the game folder where you already edit your pack.":Details(p));
            if(p==null || !Directory.Exists(p.Root))
            {
                Add(Landscape());
                Add(Box(Text("Choose your source profile",18,White,true),
                    Text("Keep editing in your usual launcher. ModLink will suggest active mods and let you choose shared files before you publish."),
                    Row(Btn("Add profile",AddProfile,true),Btn("GitHub settings",Settings))));
                return;
            }
            Add(Box(Text("Prepare a release",18,White,true),
                Text(p.Root),Text("Save a signed folder locally or publish a public GitHub release. You’ll review every file before sharing."),
                Row(AsyncBtn("Scan profile","Reading files and mod sources…",async ct=>{
                    var profile=Recheck(p);
                    var prior=Publisher.Previous(state,profile);
                    var choices=await Task.Run(()=>Publisher.SelectFiles(state,profile,prior,Profiles.Inventory(profile)),ct);
                    if(choices.Count==0)throw new InvalidOperationException("No eligible files found. Check your selected profile.");
                    EditRelease(profile,choices,prior);
                },true),Btn("Switch profile",AddProfile))));
            Add(Text("What stays local",17,White,true));
            Add(Text("Personal settings, saves, cache files, logs and launcher accounts are excluded. Only bundle content you have permission to share. Inspect selected configs and scripts for private information."));
            Add(Row(Btn(Blank(git.Login)?"Connect GitHub":"GitHub · "+git.Login,Settings)));
        }

        internal void EditRelease(Profile p,List<Selection> choices,Publication prior,Manifest draft=null,bool autoMatch=true)
        {
            int version=checked((prior.Last?.Version??0)+1);
            Begin("Creator","Select files","Release "+version+"  ·  "+p.Name+"   /   "+p.Launcher);
            string slug=Regex.Replace(p.Name.ToLowerInvariant(),"[^a-z0-9]+","-").Trim('-');
            if(slug.Length<3)slug="my-pack";
            var name=Field("Pack name",draft?.Name??prior.Last?.Name??p.Name);
            var id=Field("Pack ID",draft?.PackId??prior.Last?.PackId??slug);
            id.IsReadOnly=prior.Last!=null;
            var author=Field("Publisher",draft?.Publisher??prior.Last?.Publisher??git.Login);
            var notes=Field("Release notes",draft?.Notes??"");notes.MaxLength=2000;
            Add(Pair(Labeled("Pack name",name),Labeled("Pack ID  ·  lowercase letters, digits and hyphens",id)));
            Add(Pair(Labeled("Publisher",author),Labeled("Release notes (optional)",notes)));
            const string lookupLabel="Find exact Modrinth downloads on review (sends CurseForge mod hashes)";
            var lookup=new CheckBox{IsChecked=autoMatch,Content=new TextBlock{Text=lookupLabel,TextWrapping=TextWrapping.Wrap}};
            AutomationProperties.SetName(lookup,lookupLabel);
            if(choices.Any(c=>c.File.CurseForge!=null))Add(lookup);
            var count=Add(Text("",14,Mint,true));
            if(choices.Any(r=>r.Required))
                Add(Text("Profile rules lock required files, bundle the helper and remove private script blocks from the release copy.",13,Mint));
            if(choices.Any(r=>r.NewScript))
                Add(Text("New KubeJS scripts start selected. Use the new files filter to review them or leave a script out.",13,Mint));
            var filter=Field("Filter by path");filter.ToolTip="Filter by path";
            var list=new ListBox{Height=198,ItemTemplate=(DataTemplate)Window.FindResource("FileRow"),Margin=Gap()};
            AutomationProperties.SetName(list,"Files in the release");
            var itemStyle=new Style(typeof(ListBoxItem),(Style)Window.FindResource(typeof(ListBoxItem)));
            itemStyle.Setters.Add(new Setter(AutomationProperties.NameProperty,new Binding("Path")));
            itemStyle.Setters.Add(new Setter(FrameworkElement.ToolTipProperty,new Binding("Path")));
            list.ItemContainerStyle=itemStyle;
            var view=new ListCollectionView(choices);
            list.ItemsSource=view;
            var added=Publisher.NewFiles(prior,choices);
            var onlyNew=new CheckBox{Content="Show only new files since the last release ("+added.Count+")"};
            onlyNew.Click+=(_,__)=>view.Refresh();
            view.Filter=o=>(onlyNew.IsChecked!=true || added.Contains(((Selection)o).Path)) &&
                ((Selection)o).Path.IndexOf(filter.Text.Trim(),StringComparison.OrdinalIgnoreCase)>=0;
            filter.TextChanged+=(_,__)=>view.Refresh();
            void Count()
            {
                int custom=choices.Count(f=>f.Include && f.CustomJar);
                int approved=choices.Count(f=>f.Include && f.Bundle && f.ApprovedBundle);
                count.Text=choices.Count(f=>f.Include)+" of "+choices.Count+" selected  ·  "+
                    Format.Count(choices.Count(f=>f.Include && f.Bundle),"bundled file")+"  ·  "+
                    choices.Count(f=>f.Include && f.Method=="CurseForge")+" via CurseForge  ·  "+
                    Format.Count(choices.Count(f=>f.Include && f.Method.StartsWith("Manual")),"manual file")+
                    (custom>0?"  ·  "+Format.Count(custom,"custom mod")+" bundled automatically":"")+
                    (approved>0?"  ·  "+Format.Count(approved,"approved bundle"):"");
            }
            // Bind only visible rows. Recount after a user toggle or a bulk selection.
            list.AddHandler(CheckBox.ClickEvent,new RoutedEventHandler((s,e)=>Count()));
            Count();
            void Toggle(bool include)
            {
                foreach(Selection c in view.Cast<Selection>().ToArray())c.Include=include;
                Count();
            }
            Add(Pair(Labeled("Filter by path",filter),Stack(Text("Selection",13,White,true),
                Row(Btn("Select visible",()=>Toggle(true)),Btn("Clear visible",()=>Toggle(false))))));
            if(added.Count!=0)Add(onlyNew);
            Add(Text("Select files on the left. Use Bundle only for files you have permission to distribute. Approved bundles include a license notice. Review shows the final download sources.",13));
            var header=FileColumnHeader();
            Add(header);
            Add(list);
            // The inner scrollbar narrows the rows, so narrow the header by the same amount.
            void SyncHeader()
            {
                var scroller=Descendants(list).OfType<ScrollViewer>().FirstOrDefault();
                bool shown=scroller!=null && scroller.ComputedVerticalScrollBarVisibility==Visibility.Visible;
                double right=13+(shown?SystemParameters.VerticalScrollBarWidth:0);
                if(Math.Abs(header.Margin.Right-right)>0.1)header.Margin=new Thickness(13,0,right,4);
            }
            list.AddHandler(ScrollViewer.ScrollChangedEvent,new ScrollChangedEventHandler((_,__)=>SyncHeader()));
            list.LayoutUpdated+=(_,__)=>SyncHeader();
            Pin(Row(AsyncBtn("Review release","Hashing the selected files…",async ct=>{
                var checkedProfile=Recheck(p);
                string packId=id.Text.Trim(),title=name.Text.Trim(),creator=author.Text.Trim(),changes=notes.Text.Trim();
                if(!Policy.ValidId(packId))throw new InvalidOperationException("Use 3–64 lowercase letters, digits or hyphens, starting with a letter or digit.");
                if(Blank(creator)||Blank(title)||!choices.Any(f=>f.Include))throw new InvalidOperationException("Enter a pack name and publisher, then choose files.");
                bool automatic=lookup.IsChecked==true;
                string warning=null;
                var m=await Task.Run(async ()=>{
                    var prepared=Publisher.Prepare(checkedProfile,packId,title,creator,version,changes,choices,ct,prior.Last);
                    // Show privacy problems while the selection can still be edited. Export checks again.
                    if(prepared.RequiresRules)Publisher.CheckRules(state,checkedProfile,prepared,ct);
                    if(automatic)warning=await Distribution.ResolveAsync(checkedProfile,prepared,ct);
                    return prepared;
                },ct);
                ReviewRelease(p,choices,prior,m,automatic,warning);
            },true), AsyncBtn("Match on Modrinth","Looking up exact file matches…",async ct=>{
                var mods=choices.Where(c=>c.Include&&!c.Bundle&&c.Path.StartsWith("mods/",StringComparison.OrdinalIgnoreCase)).Select(c=>c.File).ToList();
                if(mods.Count==0)throw new InvalidOperationException("Select mods with bundling turned off first.");
                if(!Confirm("Send "+mods.Count+" selected mod hashes to Modrinth to look for exact download matches? No files or folders will be sent."))return;
                var urls=await Task.Run(()=>Modrinth.ResolveAsync(p,mods,ct),ct);
                foreach(var c in choices)if(urls.TryGetValue(c.Path,out string url)){c.File.Url=url;c.Refresh();}
                Count();Status(urls.Count==0?"No files matched on Modrinth.":Format.Count(urls.Count,"file")+" matched on Modrinth.",urls.Count==0);
            }),Btn("Cancel",Creator)));
        }

        internal void ReviewRelease(Profile p,List<Selection> choices,Publication prior,Manifest m,bool autoMatch=true,string warning=null)
        {
            Begin("Creator","Review release "+m.Version,m.Name+"  ·  "+m.Publisher+"   /   "+Details(p));
            var review=Publisher.DescribeItems(m,prior.Last);
            var bundled=m.Files.Where(f=>f.Source=="asset").ToList();
            int imported=CurseForgeImport.Count(m);
            int launcher=CurseForgeImport.CountMissing(m,m.Files);
            int manual=m.Files.Count(f=>f.Source=="manual")-launcher;
            var mods=m.Files.Where(f=>f.Path.StartsWith("mods/",StringComparison.OrdinalIgnoreCase)).ToList();
            Add(Text(Format.Count(m.Files.Count,"file")+"  ·  "+Format.Bytes(bundled.Sum(f=>f.Size))+" bundled",15,Mint,true));
            if(mods.Count>0)Add(Text(Format.Count(mods.Count,"mod")+"  ·  "+mods.Count(f=>f.Source=="asset")+" bundled  ·  "+
                mods.Count(f=>f.Source=="modrinth")+" via Modrinth  ·  "+launcher+" via CurseForge only  ·  "+
                (mods.Count(f=>f.Source=="manual")-launcher)+" manual",14,Mint,true));
            if(!Blank(warning))Add(Text(warning,13,Gold));
            if(!Blank(m.Notes))Add(Text(m.Notes));
            if(m.RequiresRules)
                Add(Text("Helper included and private commands removed. The original game files stay unchanged.",13,Mint));
            var custom=choices.Where(r=>r.CustomJar && r.Include).Select(r=>Path.GetFileName(r.Path)).ToList();
            if(custom.Count>0)Add(Text("Automatically bundled from mods — "+string.Join(", ",custom),13,Mint));
            var approved=choices.Where(r=>r.Include && r.Bundle && r.ApprovedBundle).Select(r=>Path.GetFileName(r.Path)).ToList();
            if(approved.Count>0)Add(Text("Bundled with reviewed license notices — "+string.Join(", ",approved),13,Mint));
            if(launcher>0)
            {
                var cf=new HashSet<string>(m.Files.Where(f=>f.Source=="manual" && f.CurseForge!=null).Select(f=>f.Path));
                foreach(var item in review.Where(i=>cf.Contains(i.Path)))item.Detail="CurseForge";
            }
            Add(ReviewList(review.OrderBy(i=>i.Kind=="Keep"),176,"Release changes"));
            if(imported>0)Add(Text("The first-install ZIP references "+Format.Count(imported,"mod")+", including any also on Modrinth. Existing players can import just the missing CurseForge mods.",13,Mint));
            if(manual>0)Add(Text(Format.Count(manual,"manual file")+" still needed from the original authors. You can also try Match on Modrinth.",13,Gold));
            const string permissionCopy="I reviewed the file list and removals. I have permission to share all bundled content and checked it for private information.";
            var permission=Add(new CheckBox{Content=new TextBlock{Text=permissionCopy,TextWrapping=TextWrapping.Wrap}});
            AutomationProperties.SetName(permission,permissionCopy);
            void Check()
            {
                if(permission.IsChecked!=true)throw new InvalidOperationException("Confirm your file review before publishing.");
                Recheck(p);
                if((Publisher.Previous(state,p).Last?.Version??0)+1!=m.Version)throw new IOException("A newer version exists. Scan the profile again.");
            }
            var local=AsyncBtn("Save local release","Verifying and signing the release…",async ct=>{
                Check();
                var parent=Folder("Choose a destination outside this game profile",true);
                if(parent==null)return;
                var folder=await Task.Run(()=>Publisher.Export(state,p,m,parent,ct),ct);
                Publisher.Save(state,p,m,prior.Invite,choices);
                Complete(m,folder,false,Signing.Open(Path.Combine(folder,"pack.json")).Fingerprint);
            },true);
            Pin(Row(local,Btn("Edit selection",()=>EditRelease(p,choices,prior,m,autoMatch))));
            if(Blank(git.Login))
            {
                Add(Box(Text("GitHub publishing",17,White,true),Text("Connect GitHub under Settings before preparing a public release. Local releases work without sign-in.")));
                return;
            }
            var repo=Field("Public repository",prior.Invite?.Split('/').Last()??m.PackId);
            Add(Box(Text("Public GitHub release",16,Gold,true),Text("Anyone can find and download this pack, including its file list, notes, scripts and configs.",13),
                Labeled(git.Login+"  /  repository name",repo),
                Row(AsyncBtn("Publish publicly","Signing release…",async ct=>{
                    Check();
                    string slug=repo.Text.Trim();
                    if(!Confirm("Publish "+m.Name+" v"+m.Version+" publicly to "+git.Login+"/"+slug+"? This may create a new public repository."))return;
                    string workspace=Path.Combine(state,"staging",Guid.NewGuid().ToString("N"));
                    string folder=null;
                    try
                    {
                        folder=await Task.Run(()=>Publisher.Export(state,p,m,workspace,ct),ct);
                        string invite=await git.PublishAsync(slug,folder,m,s=>Status(s),ct);
                        Publisher.Save(state,p,m,invite,choices);
                        Complete(m,invite,true,Signing.Open(Path.Combine(folder,"pack.json")).Fingerprint);
                    }
                    finally
                    {
                        if(folder!=null && Directory.Exists(folder))Publisher.CleanExport(folder);
                        if(Directory.Exists(workspace))Directory.Delete(workspace,false);
                    }
                },true))));
        }

        void Complete(Manifest m,string location,bool online,string fingerprint)
        {
            Begin("Creator",online?"Published to GitHub":"Local release saved",m.Name+"  ·  release "+m.Version);
            var code=Field("Release location",location);code.IsReadOnly=true;
            Add(Box(Text(online?"Your pack invite":"Release folder",18,White,true),code,
                Text(online?"Share this invite. Players enter it in Play / Update to check for future releases.":
                    "Share this entire folder, including pack.json and its file assets. Players can browse to pack.json in Play / Update."),
                Row(Btn(online?"Copy invite":"Copy folder path",()=>{Clipboard.SetText(location);Status("Copied.");},true),
                    Btn("Done",Creator))));
            Add(Box(Text("Publisher key",16,White,true),Text(fingerprint,13),
                Text("Players can compare this fingerprint with you before accepting their first install.",13),
                Row(Btn("Copy fingerprint",()=>{Clipboard.SetText(fingerprint);Status("Copied.");}))));
            OfferCurseForge(m);
            Add(Text("Your selections were saved. Review new mods and recheck Bundle for any JAR or ZIP files outside your approvals and publishing rules.",13));
        }

        internal void Settings()
        {
            Begin("Settings","Settings","Public packs work without a player account. GitHub sign-in is for publishers.");
            AppUpdateSettings();
            var client=Field("GitHub client ID",ClientId);
            var slug=Field("GitHub App slug",AppSlug);
            var code=Text("",15,Mint,true);
            void Configure()
            {
                if(!Regex.IsMatch(client.Text.Trim(),@"\A[A-Za-z0-9._-]{6,100}\z"))throw new InvalidOperationException("Enter the public GitHub App client ID.");
                if(!Blank(slug.Text) && !Regex.IsMatch(slug.Text.Trim(),@"\A[a-zA-Z0-9-]{1,100}\z"))throw new InvalidOperationException("Enter the app slug only.");
                if(client.Text.Trim()!=ClientId)git.SignOut();
                prefs.ClientId=client.Text.Trim();prefs.AppSlug=slug.Text.Trim();
                Save();git.Dispose();git=new GitHub(state,ClientId);
            }
            Add(Box(Text(Blank(git.Login)?"Connect GitHub":"Signed in as "+git.Login,17,White,true),
                Text("Use a registered GitHub App with device flow enabled. Install it on your GitHub account and authorize this computer. Use only a public client ID, never a token or client secret.",13),
                Pair(Labeled("Client ID",client),Labeled("App slug (for installation)",slug)),
                Row(Btn("Install GitHub App",()=>{
                    if(Blank(slug.Text))throw new InvalidOperationException("Enter the GitHub App slug to open its installation page.");
                    Configure();OpenUrl("https://github.com/apps/"+prefs.AppSlug+"/installations/new");
                }),AsyncBtn("Sign in","Requesting a device code…",async ct=>{
                    Configure();
                    string login=await git.SignInAsync((url,value)=>Window.Dispatcher.Invoke(()=>{
                        code.Text="Enter "+value+" at "+url+". Keep this code private."; OpenUrl(url);
                    }),ct);
                    Settings();Status("Connected to GitHub as "+login+".");
                },true),Btn("Sign out",()=>{git.SignOut();Settings();Status("Local GitHub session removed.");})),code));
            Add(Box(Text("Desktop shortcut",17,White,true),Text("Setup adds ModLink to your desktop and Start menu. You can recreate a missing desktop shortcut here or add one for a portable copy.",13),
                Row(Btn("Create desktop shortcut",CreateShortcut))));
            Add(Text("Local data",16,White,true));Add(Text(state,13));
            Add(Text("This folder holds your profile links, publishing choices and Windows-protected signing key. Keep it private and preserve it to sign future releases.",13));
        }

        void CreateShortcut()
        {
            string file=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),"ModLink.lnk");
            if(File.Exists(file)) throw new IOException("A ModLink desktop shortcut already exists.");
            dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true));
            dynamic link=shell.CreateShortcut(file);
            link.TargetPath=typeof(Desktop).Assembly.Location;
            link.WorkingDirectory=AppDomain.CurrentDomain.BaseDirectory;
            link.Description="ModLink";
            link.Save();Status("Desktop shortcut created.");
        }
    }
}
