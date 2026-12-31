using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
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
                    var files=await Task.Run(()=>Profiles.Inventory(profile),ct);
                    var choices=Publisher.Restore(files,prior.Last,prior.SkippedMods);
                    if(choices.Count==0)throw new InvalidOperationException("No eligible files found. Check your selected profile.");
                    EditRelease(profile,choices,prior);
                },true),Btn("Switch profile",AddProfile))));
            Add(Text("What stays local",17,White,true));
            Add(Text("Personal settings, saves, cache files, logs and launcher accounts are excluded. Only bundle content you have permission to share. Inspect selected configs and scripts for private information."));
            Add(Row(Btn(Blank(git.Login)?"Connect GitHub":"GitHub · "+git.Login,Settings)));
        }

        internal void EditRelease(Profile p,List<Selection> choices,Publication prior,Manifest draft=null)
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
            var count=Add(Text("",14,Mint,true));
            var filter=Field("Filter by file path");filter.ToolTip="Filter by file path";
            var list=new ListBox{Height=198,ItemTemplate=(DataTemplate)Window.FindResource("FileRow"),Margin=Gap()};
            var view=new ListCollectionView(choices);
            list.ItemsSource=view;
            var added=Publisher.NewFiles(prior,choices);
            var onlyNew=new CheckBox{Content="Show only new files since the last release ("+added.Count+")"};
            onlyNew.Click+=(_,__)=>view.Refresh();
            view.Filter=o=>(onlyNew.IsChecked!=true || added.Contains(((Selection)o).Path)) &&
                ((Selection)o).Path.IndexOf(filter.Text.Trim(),StringComparison.OrdinalIgnoreCase)>=0;
            filter.TextChanged+=(_,__)=>view.Refresh();
            void Count()=>count.Text=choices.Count(f=>f.Include)+" of "+choices.Count+" selected  ·  "+
                choices.Count(f=>f.Include && f.Bundle)+" bundled  ·  "+choices.Count(f=>f.Include && f.Method.StartsWith("Manual"))+" manual";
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
            Add(Text("Select files on the left. Choose Bundle only if you have permission to distribute a copy. Other files use a download link or require the original file.",13));
            Add(list);
            Add(Row(AsyncBtn("Review release","Hashing the selected files…",async ct=>{
                var checkedProfile=Recheck(p);
                string packId=id.Text.Trim(),title=name.Text.Trim(),creator=author.Text.Trim(),changes=notes.Text.Trim();
                if(!Policy.ValidId(packId))throw new InvalidOperationException("Use 3–64 lowercase letters, digits or hyphens, starting with a letter or digit.");
                if(Blank(creator)||Blank(title)||!choices.Any(f=>f.Include))throw new InvalidOperationException("Enter a pack name and publisher, then choose files.");
                var m=await Task.Run(()=>Publisher.Prepare(checkedProfile,packId,title,creator,version,changes,choices,ct,prior.Last),ct);
                ReviewRelease(p,choices,prior,m);
            },true), AsyncBtn("Match on Modrinth","Looking up exact file matches…",async ct=>{
                var mods=choices.Where(c=>c.Include&&!c.Bundle&&c.Path.StartsWith("mods/",StringComparison.OrdinalIgnoreCase)).Select(c=>c.File).ToList();
                if(mods.Count==0)throw new InvalidOperationException("Select mods with bundling turned off first.");
                if(!Confirm("Send "+mods.Count+" selected mod hashes to Modrinth to look for exact download matches? No files or folders will be sent."))return;
                var urls=await Task.Run(()=>Modrinth.ResolveAsync(p,mods,ct),ct);
                foreach(var c in choices)if(urls.TryGetValue(c.Path,out string url)){c.File.Url=url;c.Refresh();}
                Count();Status(urls.Count+" files matched on Modrinth.");
            }),Btn("Cancel",Creator)));
        }

        internal void ReviewRelease(Profile p,List<Selection> choices,Publication prior,Manifest m)
        {
            Begin("Creator","Review release "+m.Version,m.Name+"  ·  "+m.Publisher+"   /   "+Details(p));
            var lines=Publisher.Describe(m,prior.Last);
            var bundled=m.Files.Where(f=>f.Source=="asset").ToList();
            int manual=m.Files.Count(f=>f.Source=="manual");
            Add(Text(m.Files.Count+" files  ·  "+Format.Bytes(bundled.Sum(f=>f.Size))+" bundled  ·  "+
                m.Files.Count(f=>f.Source=="modrinth")+" Modrinth  ·  "+manual+" manual",15,Mint,true));
            if(!Blank(m.Notes))Add(Text(m.Notes));
            Add(Lines(lines.OrderBy(s=>s.StartsWith("Keep")),176));
            int imported=CurseForgeImport.Count(m);
            if(imported>0)Add(Text("The first-install CurseForge ZIP will reference "+Format.Count(imported,"mod")+". Players with matching files can reuse them.",13,Mint));
            if(manual>0)Add(Text("For remaining manual files, players need the exact version from its author. You can also try Match on Modrinth.",13,Gold));
            var permission=Add(new CheckBox{Content=new TextBlock{Text="I reviewed the file list and removals. I have permission to share all bundled content and checked it for private information.",TextWrapping=TextWrapping.Wrap}});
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
            Add(Row(local,Btn("Edit selection",()=>EditRelease(p,choices,prior,m))));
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
                Text(online?"Share this invite once. Players enter it in Play / Update to check for future releases.":
                    "Share this entire folder, including pack.json and its file assets. Players can browse to pack.json in Play / Update."),
                Row(Btn(online?"Copy invite":"Copy folder path",()=>{Clipboard.SetText(location);Status("Copied.");},true),
                    Btn("Done",Creator))));
            Add(Box(Text("Publisher key",16,White,true),Text(fingerprint,13),
                Text("Players can compare this fingerprint with you before accepting their first install.",13),
                Row(Btn("Copy fingerprint",()=>{Clipboard.SetText(fingerprint);Status("Copied.");}))));
            OfferCurseForge(m);
            Add(Text("Your selections were saved. Review new mods and confirm any permission to bundle JAR or ZIP files again before each release.",13));
        }

        internal void Settings()
        {
            Begin("Settings","Settings","Public packs work without a player account. GitHub sign-in is for publishers.");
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
            Add(Box(Text("Portable app",17,White,true),Text("You can keep this executable wherever you want. The optional shortcut points to its current location. No service runs in the background.",13),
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
