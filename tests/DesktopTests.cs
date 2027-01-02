using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ModLink
{
    internal static class DesktopTests
    {
        // Render only the visual tree. No desktop window, account or launcher is opened.
        public static void Run(string root)
        {
            var state=Path.Combine(root,"state");
            var app=new Application();
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            int fetches=0,swaps=0,cleanups=0;
            var pending=new TaskCompletionSource<AppUpdate>();
            Func<CancellationToken,Task<AppUpdate>> fetch=ct=>pending.Task;
            var service=new AppUpdates(ct=>{Interlocked.Increment(ref fetches);return fetch(ct);},
                _=>swaps++,()=>cleanups++);
            int launcherImports=0;
            Action<string> submitImport=_=>throw new Exception("Unexpected import");
            using var d=new Desktop(state,service,(zip,ct)=>{launcherImports++;submitImport(zip);});
            int checks=0;
            void Check(bool ok,string message) {if(!ok)throw new Exception("Desktop: "+message);checks++;}
            var panel=d.Get<StackPanel>("Page");
            var actions=d.Get<WrapPanel>("Actions");
            var actionBar=d.Get<Border>("ActionBar");
            var scroll=d.Get<ScrollViewer>("Scroll");
            var screen=(FrameworkElement)d.Window.Content;
            void Layout(int w,int h)
            {
                screen.Measure(new Size(w,h));screen.Arrange(new Rect(0,0,w,h));screen.UpdateLayout();
            }
            void Render(string name,int w=1030,int h=735)
            {
                Layout(w,h);
                var bmp=new RenderTargetBitmap(w,h,96,96,PixelFormats.Pbgra32);
                bmp.Render(screen);
                var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bmp));
                using var file=File.Create(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,name+".png"));
                png.Save(file);
                Check(panel.Children.Count>2 && panel.ActualWidth>400 && panel.ActualWidth<w,"layout "+name);
            }
            T Find<T>(string name) where T:ContentControl=>
                Descend(screen).OfType<T>().First(v=>v.Content?.ToString()==name);
            void Click(string label)=>Find<Button>(label).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            void Wait(Func<bool> finished=null)
            {
                DateTime limit=DateTime.UtcNow.AddSeconds(15);
                var frame=new DispatcherFrame();
                var timer=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(15) };
                timer.Tick+=(_,__)=>
                {
                    if((finished?.Invoke()??d.Get<Grid>("Work").IsEnabled)|| DateTime.UtcNow>=limit)frame.Continue=false;
                };
                timer.Start();Dispatcher.PushFrame(frame);timer.Stop();
                Check(finished?.Invoke()??d.Get<Grid>("Work").IsEnabled,"worker timeout");
            }
            List<FrameworkElement> TabStops()=>Descend(screen).OfType<FrameworkElement>()
                .Where(e=>e.Focusable && e.IsEnabled && e.Visibility==Visibility.Visible && e is Control c && c.IsTabStop).ToList();
            string AccessibleName(FrameworkElement element)
            {
                var peer=UIElementAutomationPeer.CreatePeerForElement(element);
                string peerName=peer?.GetName();
                if(!string.IsNullOrWhiteSpace(peerName))return peerName.Trim();
                string name=AutomationProperties.GetName(element);
                if(!string.IsNullOrWhiteSpace(name))return name.Trim();
                if(element is ContentControl control)
                {
                    if(control.Content is string text)return text;
                    if(control.Content is TextBlock label)return label.Text;
                    if(control.Content is DependencyObject content)
                        return string.Join(" ",Descend(content).OfType<TextBlock>().Select(t=>t.Text).Where(t=>!string.IsNullOrWhiteSpace(t)));
                }
                return "";
            }
            void CheckAccessible(string view)
            {
                var stops=TabStops();
                Check(stops.Count>0,"tab stops "+view);
                foreach(var stop in stops)
                    Check(!string.IsNullOrWhiteSpace(AccessibleName(stop)),view+" accessible name for "+stop.GetType().Name+" "+stop);
                Check(Descend(screen).OfType<Button>().All(b=>!b.IsDefault),"no default button in "+view);
                Check(Descend(screen).OfType<Button>().All(b=>!b.IsCancel),"no automatic cancel in "+view);
            }
            void CheckPinned(string view)
            {
                var stops=TabStops();
                var actionStops=Descend(actions).OfType<FrameworkElement>().Where(stops.Contains).ToList();
                var contentStops=stops.Except(actionStops).ToList();
                Check(actionStops.Count>0 && contentStops.Count>0,"pinned actions in tab order "+view);
                Check(stops.IndexOf(contentStops.Last())<stops.IndexOf(actionStops.First()),"actions follow content "+view);
                var origin=actionBar.TransformToAncestor(screen).Transform(new Point(0,0));
                Check(actionBar.Visibility==Visibility.Visible && origin.Y+actionBar.ActualHeight<=screen.ActualHeight+0.5,
                    "action bar inside window "+view);
            }
            // First-run invite instructions, placeholder and accessible names.
            Render("player");
            CheckAccessible("player");
            var invite=Descend(panel).OfType<TextBox>().Single();
            var placeholder=Descend(panel).OfType<TextBlock>().Single(t=>t.Text=="For example: lantern-friends/lantern-lake");
            Check(invite.Text=="" && placeholder.Visibility==Visibility.Visible,"invite placeholder shown");
            Check(Descend(panel).OfType<TextBlock>().Any(t=>t.Text.Contains("lantern-friends/lantern-lake") && t!=placeholder),
                "example invite in the instructions");
            Check(AutomationProperties.GetName(invite)=="GitHub invite or local pack.json","invite accessible name");
            Check(AutomationProperties.GetHelpText(invite).Contains("lantern-friends/lantern-lake"),"invite help example");
            Click("Preview invite");Wait();
            Check(invite.Text=="" && placeholder.Visibility==Visibility.Visible,"placeholder never submitted");
            Check(d.Get<TextBlock>("Status").Text.Contains("Enter an invite such as lantern-friends/lantern-lake"),"empty invite explains the example");
            invite.Text="lantern-friends/lantern-lake";
            Check(placeholder.Visibility==Visibility.Collapsed,"placeholder hides on entry");
            invite.Text="";
            Check(placeholder.Visibility==Visibility.Visible,"placeholder returns when cleared");
            d.Get<Button>("Creator").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Render("creator");CheckAccessible("creator");
            d.Settings();Render("settings",850,590);CheckAccessible("settings");

            // No GitHub or file replacement in UI tests. Exercise the real dispatcher
            // with a pending request so opting out can race a completed download.
            Check(AppUpdates.Official("")==null,"local builds have no release source");
            Check(d.Get<TextBlock>("AppVersion").Text.EndsWith(AppUpdates.Current.ToString(3)),"running version");
            var automatic=Find<CheckBox>("Automatically update ModLink on launch");
            var manual=Find<Button>("Check and install");
            Check(automatic.IsChecked==true && fetches==0,"default on, no work before window renders");
            d.OnAppReady(null,EventArgs.Empty);
            Wait(()=>fetches==1);
            Check(cleanups==1&&!manual.IsEnabled&&d.Get<Grid>("Work").IsEnabled,"background check independent of pack work");
            Check(d.CheckAppAsync().IsCompleted && fetches==1,"no overlapping checks");
            automatic.IsChecked=false;
            automatic.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            pending.SetResult(new AppUpdate{Version=new Version(1,0,0)});
            Wait(()=>manual.IsEnabled);
            Check(swaps==0 && Json.Read<Preferences>(Path.Combine(state,"preferences.json")).DisableAppUpdates,"opt out cancels installation and persists");
            using(var reopened=new Desktop(state,service))
            {
                reopened.OnAppReady(null,EventArgs.Empty);
                Check(cleanups==2 && fetches==1,"disabled on relaunch, cleanup still runs");
            }
            fetch=ct=>Task.FromException<AppUpdate>(new IOException("offline"));
            Click("Check and install");Wait(()=>manual.IsEnabled);
            Check(fetches==2 && swaps==0 && d.Get<Grid>("Work").IsEnabled,"manual retry handles offline");
            fetch=ct=>Task.FromResult<AppUpdate>(null);
            Click("Check and install");Wait(()=>manual.IsEnabled);
            Check(fetches==3 && swaps==0,"manual check current");
            fetch=ct=>Task.FromResult(new AppUpdate { Version=new Version(1,0,0) });
            Click("Check and install");Wait(()=>swaps==1);
            Check(!manual.IsEnabled&&d.Get<TextBlock>("AppNotice").Text.Contains("1.0.0"),"restart notice and no repeat swap");
            d.Get<TextBlock>("AppNotice").Visibility=Visibility.Collapsed;

            // Review row shapes, labels and high contrast are tested without color.
            foreach(var kind in new[]{"Add","Update","Remove","Conflict","Overwrite","Keep","Adopt","Repair","Info"})
            {
                var item=new ReviewItem{Kind=kind,Path="config/example.toml",Detail="local edit"};
                var row=ReviewLook.Present(item);
                Check(row.Icon!=null && row.Label==kind && row.Subject=="config/example.toml  ·  local edit" && row.Tooltip==row.Subject,
                    "review row "+kind);
                var mono=ReviewLook.Present(item,true);
                Check(mono.Tone==Brushes.White && mono.LabelBrush==Brushes.White && mono.TextBrush==Brushes.White &&
                    mono.Icon.ToString()==row.Icon.ToString(),"high contrast row "+kind);
            }
            var categoryIcons=new[]{"Add","Update","Remove","Conflict"}
                .Select(k=>ReviewLook.Present(new ReviewItem{Kind=k,Path="mods/x.jar"}).Icon.ToString()).ToList();
            Check(categoryIcons.Distinct().Count()==4,"distinct category icons");
            var categoryLabels=new[]{"Add","Update","Remove","Conflict"}
                .Select(k=>ReviewLook.Present(new ReviewItem{Kind=k,Path="mods/x.jar"}).Label);
            Check(categoryLabels.Distinct().Count()==4 && categoryLabels.All(l=>!string.IsNullOrWhiteSpace(l)),"distinct category labels");
            var probeItems=new[]{"Add","Update","Remove","Conflict"}
                .Select(k=>ReviewLook.Present(new ReviewItem{Kind=k,Path="mods/"+k.ToLowerInvariant()+".jar",Detail="local edit"})).ToList();
            var probeList=new ListBox{ItemTemplate=(DataTemplate)d.Window.FindResource("ReviewRow"),ItemsSource=probeItems};
            var probeHost=new Grid{Width=600,Height=180};probeHost.Children.Add(probeList);
            probeHost.Measure(new Size(600,180));probeHost.Arrange(new Rect(0,0,600,180));probeHost.UpdateLayout();
            var probeRows=Descend(probeList).OfType<ListBoxItem>().ToList();
            Check(probeRows.Count==4,"four review categories rendered");
            var probeIcons=new List<string>();
            for(int i=0;i<probeRows.Count;i++)
            {
                var shape=Descend(probeRows[i]).OfType<System.Windows.Shapes.Path>().FirstOrDefault();
                var label=Descend(probeRows[i]).OfType<TextBlock>().FirstOrDefault(t=>t.Text==probeItems[i].Label);
                var subject=Descend(probeRows[i]).OfType<TextBlock>().FirstOrDefault(t=>t.FontFamily.Source=="Consolas");
                Check(shape!=null && shape.Data!=null && label!=null && subject!=null && subject.ToolTip?.ToString()==subject.Text,
                    "review category rendered "+probeItems[i].Label);
                probeIcons.Add(shape?.Data?.ToString()??"");
            }
            Check(probeIcons.Distinct().Count()==4,"four distinct category shapes rendered");

            // Original application icon: embedded in the window and the executable.
            var icon=d.Window.Icon as BitmapFrame;
            Check(icon!=null && icon.Decoder is IconBitmapDecoder,"window icon");
            var iconDecoder=(IconBitmapDecoder)icon.Decoder;
            var iconWidths=iconDecoder.Frames.Select(f=>f.PixelWidth).ToList();
            Check(new[]{16,24,32,48,256}.All(iconWidths.Contains),"icon covers small and large sizes");
            var large=new FormatConvertedBitmap(iconDecoder.Frames.OrderByDescending(f=>f.PixelWidth).First(),PixelFormats.Bgra32,null,0);
            var pixels=new byte[large.PixelWidth*large.PixelHeight*4];large.CopyPixels(pixels,large.PixelWidth*4,0);
            bool hasGreen=false,hasDark=false;
            for(int i=0;i<pixels.Length;i+=4)
            {
                if(pixels[i+1]>180 && pixels[i+2]>100)hasGreen=true;
                if(pixels[i]<40 && pixels[i+1]<40 && pixels[i+2]<40)hasDark=true;
            }
            Check(hasGreen && hasDark,"icon uses the original stacked logo colors");
            Check(d.Window.MinWidth==860 && d.Window.MinHeight==610,"minimum window size");

            var game=Directory.CreateDirectory(Path.Combine(root,"test")).FullName;
            File.WriteAllText(Path.Combine(game,"minecraftinstance.json"),"{\"name\":\"Lantern Lake\",\"gameVersion\":\"1.20.1\",\"isUnlocked\":true,\"baseModLoader\":{\"name\":\"forge-47.4.0\"}}");
            Directory.CreateDirectory(Path.Combine(game,"mods"));
            File.WriteAllText(Path.Combine(game,"mods","lantern.jar"),"synthetic");
            const string longMod="mods/lanterns-and-fireflies-compatibility-patch-for-minecraft-1-20-1-very-long-mod-name.jar";
            File.WriteAllText(Path.Combine(game,longMod),"synthetic long mod");
            Directory.CreateDirectory(Path.Combine(game,"config"));
            File.WriteAllText(Path.Combine(game,"config","camp.json"),"{}");
            var profile=Profiles.Inspect(game);
            d.Player();d.Inspect(profile);Render("confirm");
            Click("Use this profile");Render("linked");
            d.Creator();Render("publish");
            Click("Scan profile");Wait();Render("selection");CheckAccessible("selection");
            var list=Descend(panel).OfType<ListBox>().Single();
            Check(list.Items.Count==3,"file inventory");
            var header=Descend(panel).OfType<TextBlock>().Select(t=>t.Text).ToList();
            Check(new[]{"File","Size","Source","Bundle"}.All(header.Contains),"file column labels");
            var boxes=Descend(list).OfType<CheckBox>().ToList();
            Check(boxes.Count==6,"file toggles");
            var longRow=((Selection)list.Items.Cast<Selection>().Single(s=>s.Path==longMod));
            var configRow=((Selection)list.Items.Cast<Selection>().Single(s=>s.Path=="config/camp.json"));
            Check(longRow.Include && !longRow.Bundle && longRow.Method=="Manual file","long mod defaults");
            Check(longRow.IncludeName=="Include "+longMod && longRow.BundleName=="Bundle "+longMod,"row accessible names");
            Check(configRow.Include==false && configRow.Bundle,"unchecked config default");
            Render("selection-narrow",860,610);
            var longItem=(ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(longRow);
            var pathBlock=Descend(longItem).OfType<TextBlock>().First(t=>t.Text==longMod);
            Check(pathBlock.TextTrimming==TextTrimming.CharacterEllipsis && pathBlock.ActualWidth>0,"long filename trims at narrow width");
            var unconstrained=new FormattedText(longMod,CultureInfo.InvariantCulture,FlowDirection.LeftToRight,
                new Typeface(pathBlock.FontFamily,pathBlock.FontStyle,pathBlock.FontWeight,pathBlock.FontStretch),pathBlock.FontSize,Brushes.White,1.0);
            Check(unconstrained.Width>pathBlock.ActualWidth+1,"long filename uses a constrained column");
            var includeBox=Descend(longItem).OfType<CheckBox>().First(b=>!(b.Content is string s && s=="Bundle"));
            Check(includeBox.Focusable && includeBox.IsTabStop && includeBox.ToolTip?.ToString()==longMod,"long filename tooltip and focus");
            var sourceBlock=Descend(longItem).OfType<TextBlock>().First(t=>t.Text==longRow.Method);
            Check(sourceBlock.ToolTip?.ToString()==longRow.SourceHelp && longRow.SourceHelp.EndsWith("."),"source label tooltip");
            var configItem=(ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(configRow);
            var configBox=Descend(configItem).OfType<CheckBox>().First(b=>!(b.Content is string s && s=="Bundle"));
            Check(configBox.IsChecked==false && configBox.ToolTip?.ToString()=="config/camp.json","unchecked config row");
            boxes[1].IsChecked=true;
            Check(((Selection)list.Items[0]).Bundle,"bundle binding");
            Click("Select visible");
            var fields=Descend(panel).OfType<TextBox>().ToList();
            fields[2].Text="Creator";
            Click("Review release");Wait();Render("release");CheckAccessible("release");CheckPinned("release");
            Render("release-narrow",860,610);CheckPinned("release narrow");
            Check(Find<Button>("Save local release")!=null,"local publisher ready");
            var reviewList=Descend(panel).OfType<ListBox>().Single(l=>AutomationProperties.GetName(l)=="Release changes");
            var reviewRows=Descend(reviewList).OfType<ListBoxItem>().ToList();
            Check(reviewRows.Count==3,"release review rows");
            foreach(var reviewRow in reviewRows)
            {
                var iconShape=Descend(reviewRow).OfType<System.Windows.Shapes.Path>().FirstOrDefault();
                Check(iconShape!=null && iconShape.Data!=null && iconShape.Width==12,"release row icon");
                var label=Descend(reviewRow).OfType<TextBlock>().First(t=>t.FontWeight==FontWeights.SemiBold);
                Check(!string.IsNullOrWhiteSpace(label.Text),"release row text label");
                var subject=Descend(reviewRow).OfType<TextBlock>().First(t=>t.FontFamily.Source=="Consolas");
                Check(!string.IsNullOrWhiteSpace(subject.Text) && subject.ToolTip?.ToString()==subject.Text,"release path tooltip");
            }
            var m=Publisher.Prepare(profile,"lake","Lantern Lake","Creator",1,"Added new lanterns.",Publisher.Restore(Profiles.Inventory(profile),null).Select(r=>{r.Bundle=r.Include=true;return r;}),CancellationToken.None);
            var folder=Publisher.Export(state,profile,m,root,CancellationToken.None);
            Publisher.Save(state,profile,m,"",Publisher.Restore(Profiles.Inventory(profile),m));
            File.WriteAllText(Path.Combine(game,"config","next.toml"),"example=true");
            d.Creator();Click("Scan profile");Wait();Render("next-release");
            Check(actionBar.Visibility==Visibility.Visible && actions.Children.Count>0,"publisher actions pinned in next release");
            var newFiles=Find<CheckBox>("Show only new files since the last release (1)");
            newFiles.IsChecked=true;
            newFiles.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            var filtered=Descend(panel).OfType<ListBox>().Single();
            Check(filtered.Items.Count==1 && ((Selection)filtered.Items[0]).Path=="config/next.toml" &&
                !((Selection)filtered.Items[0]).Include,"review only additions without selecting them");
            Render("next-release-narrow",860,610);CheckPinned("next release narrow");CheckAccessible("next release narrow");
            Check(scroll.ScrollableHeight>0,"next release still scrolls at minimum size");
            scroll.ScrollToEnd();screen.UpdateLayout();
            Check(scroll.VerticalOffset>0,"scroll keeps working");
            scroll.ScrollToTop();
            Check(Find<Button>("Review release")!=null && Find<Button>("Match on Modrinth")!=null,"review actions stay visible");
            Click("Select visible");
            Check(((Selection)filtered.Items[0]).Include,"opt into new files from the filtered list");
            var localRules=PublishRules.Folder(state,profile);
            const string script="kubejs/server_scripts/entry.js";
            const string newScript="kubejs/server_scripts/round.js";
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(game,script)));
            File.WriteAllText(Path.Combine(game,script),"localOnly();\nstart();\n");
            File.WriteAllText(Path.Combine(game,newScript),"localOnly();\n");
            Json.Write(Path.Combine(localRules,"rules.json"),new PublishRules {
                PackId="lake",HelperPath="mods/helper.jar",HelperHash=Files.Key("local helper"),
                AutoIncludeKubeJsScripts=true,
                ApprovedJarHashes=new List<string>{Files.Key("synthetic long mod")},
                DependencyPath="mods/lantern.jar",DependencyHash=Files.Key("synthetic"),
                ScriptPath=script,ExcludeFolder="kubejs/assets/generated/",RejectText=new List<string>{"localOnly"},
                PrivateBlocks=new List<PublishRules.PrivateBlock>{new PublishRules.PrivateBlock {
                    Lines=1,FirstLineHash=Files.Key("localOnly();"),Hash=Files.Key("localOnly();\n")}}
            });
            File.WriteAllText(Path.Combine(localRules,"helper.jar"),"local helper");
            d.Creator();Click("Scan profile");Wait();Render("protected-release");
            var protectedList=Descend(panel).OfType<ListBox>().Single();
            var custom=protectedList.Items.Cast<Selection>().Single(s=>s.Path==longMod);
            var customItem=(ListBoxItem)protectedList.ItemContainerGenerator.ContainerFromItem(custom);
            var customBoxes=Descend(customItem).OfType<CheckBox>().ToList();
            Check(customBoxes.Count==2 && customBoxes.All(c=>c.IsChecked==true) && customBoxes[0].IsEnabled &&
                !customBoxes[1].IsEnabled && custom.SourceHelp.Contains("automatically"),"custom mod is automatically bundled");
            Check(Descend(panel).OfType<TextBlock>().Any(t=>t.Text.Contains("1 custom mod bundled automatically")),"custom bundle count");
            var addedScript=protectedList.Items.Cast<Selection>().Single(s=>s.Path==newScript);
            Check(addedScript.Include && addedScript.Bundle && addedScript.CanSelect && !addedScript.CanBundle &&
                Descend(panel).OfType<TextBlock>().Any(t=>t.Text.Contains("New KubeJS scripts start selected")),"new KubeJS script selected");
            Click("Clear visible");
            Check(protectedList.Items.Cast<Selection>().Count(s=>s.Include)==3,"bulk clearing retains required rows");
            var helperItem=(ListBoxItem)protectedList.ItemContainerGenerator.ContainerFromIndex(0);
            var fixedBoxes=Descend(helperItem).OfType<CheckBox>().ToList();
            Check(fixedBoxes.Count==2 && fixedBoxes.All(c=>c.IsChecked==true && !c.IsEnabled),"protected helper is locked");
            Click("Select visible");
            Click("Review release");Wait();
            Check(d.Get<TextBlock>("Status").Text.Contains(newScript) && Descend(panel).Contains(protectedList),
                "privacy check identifies the script before review and allows editing");
            addedScript.Include=false;
            Click("Review release");Wait();Render("protected-review");
            Check(Descend(panel).OfType<TextBlock>().Any(t=>t.Text.Contains("Automatically bundled") &&
                t.Text.Contains(Path.GetFileName(longMod))),"review shows custom JAR");
            Check(Descend(panel).OfType<TextBlock>().Any(t=>t.Text.Contains("private commands removed")),"protected release status");
            string subscriber=Directory.CreateDirectory(Path.Combine(root,"target")).FullName;
            File.WriteAllText(Path.Combine(subscriber,"minecraftinstance.json"),File.ReadAllText(Path.Combine(game,"minecraftinstance.json")).Replace("Lantern Lake","New profile"));
            var path=Path.Combine(folder,"pack.json");
            d.Player(true);
            Descend(panel).OfType<TextBox>().Single().Text=path;
            Click("Preview invite");Wait();
            Check(Descend(panel).OfType<TextBlock>().Any(t=>t.Text=="Choose a compatible profile"),"preview with another profile selected");
            Click("Choose profile");d.Inspect(Profiles.Inspect(subscriber));Render("second");Click("Use this profile");Render("selected");
            Check(Descend(panel).OfType<TextBox>().Single().Text==path,"preview retained for new profile");
            Click("Check for updates");Wait();Render("install");CheckAccessible("install");CheckPinned("install");
            var planList=Descend(panel).OfType<ListBox>().Single(l=>AutomationProperties.GetName(l)=="Changes for this profile");
            Check(Descend(planList).OfType<ListBoxItem>().Count()==3,"player change rows");
            Click("Install and link");Wait();
            Check(!File.Exists(Path.Combine(subscriber,"mods","lantern.jar")),"trust required");
            Descend(panel).OfType<CheckBox>().First().IsChecked=true;
            Click("Install and link");Wait();Render("installed");
            Check(File.Exists(Path.Combine(subscriber,"mods","lantern.jar")),"installed via desktop");
            Check(File.Exists(Path.Combine(subscriber,"config","camp.json")),"config installed via desktop");
            Check(Descend(panel).OfType<TextBox>().Single().Text==path,"invite carried over");
            Click("Check for updates");Wait();Render("current");CheckAccessible("current");CheckPinned("current");
            Check(Descend(panel).OfType<TextBlock>().Any(t=>t.Text=="All files match"),"no-op review");

            // Model a pre-ModLink import with an exact config ahead of two older mods.
            var imported=Profiles.Inspect(subscriber);
            Sync.Unlink(state,imported);
            var oldMod=Path.Combine(subscriber,"mods","lantern.jar");
            File.WriteAllText(oldMod,"old lantern");
            File.WriteAllText(Path.Combine(subscriber,longMod),"old compatibility patch");
            bool HasButton(string name)=>Descend(screen).OfType<Button>().Any(b=>b.Content?.ToString()==name);
            void CheckReviewOrder(string kind)
            {
                var rows=Descend(panel).OfType<ListBox>().Single(l=>AutomationProperties.GetName(l)=="Changes for this profile")
                    .Items.Cast<ReviewRowView>().Select(r=>r.Label);
                Check(rows.SequenceEqual(new[]{kind,kind,"Adopt"}),kind+" rows appear before existing matches");
            }
            d.Player();Click("Check for updates");Wait();Render("conflicts");CheckReviewOrder("Conflict");
            Check(!HasButton("Install and link") && !HasButton("Apply update"),"no install before resolving conflicts");
            Render("conflicts-narrow",860,610);CheckAccessible("conflicts");CheckPinned("conflicts");
            Click("Overwrite conflicts…");Wait();Render("overwrite");CheckReviewOrder("Overwrite");
            Render("overwrite-narrow",860,610);CheckAccessible("overwrite");CheckPinned("overwrite");
            var approval=Descend(panel).OfType<CheckBox>().First();
            Check(approval.IsChecked==false && AccessibleName(approval).IndexOf("overwrite",StringComparison.OrdinalIgnoreCase)>=0,
                "trust explicitly names overwrites and starts unchecked");
            approval.IsChecked=true;
            Click("Cancel overwrites");Wait();Layout(860,610);CheckReviewOrder("Conflict");
            Check(!HasButton("Install and link") && !Sync.Linked(state,imported) && File.ReadAllText(oldMod)=="old lantern",
                "cancel returns to protected review without installing");
            Click("Overwrite conflicts…");Wait();Layout(860,610);
            approval=Descend(panel).OfType<CheckBox>().First();
            Check(approval.IsChecked==false,"cancel discards previous consent");
            Click("Install and link");Wait();
            Check(!Sync.Linked(state,imported) && File.ReadAllText(oldMod)=="old lantern","no overwrite without trust");
            approval.IsChecked=true;
            Click("Install and link");Wait();Render("overwrite-installed");
            Check(Sync.Linked(state,imported) && File.ReadAllText(oldMod)=="synthetic" &&
                File.ReadAllText(Path.Combine(subscriber,longMod))=="synthetic long mod","overwrite installs into existing profile");
            Check(HasButton("Open backup folder") &&
                File.ReadAllText(Directory.GetFiles(Path.Combine(state,"backups"),"lantern.jar",SearchOption.AllDirectories).Single())=="old lantern",
                "desktop offers the saved original after overwrite");
            File.WriteAllText(oldMod,"new local edit");
            Click("Check for updates");Wait();Layout(860,610);
            Check(!HasButton("Apply update") && HasButton("Overwrite conflicts…"),"overwrite permission ends after install");
            Click("Overwrite conflicts…");Wait();Layout(860,610);
            Check(HasButton("Apply update") && Descend(panel).OfType<CheckBox>().First().IsChecked==false,
                "linked overwrite requires fresh update approval");

            // A manual-only file still blocks apply when other mods have launcher references.
            var imports=new Manifest{PackId="lantern-game",Name="Lantern Lake",Version=1,Publisher="Creator",
                Minecraft="1.20.1",Loader="forge",LoaderVersion="47.4.0"};
            imports.Files.Add(new PackFile{Path="mods/candle.jar",Source="manual",Sha256=Files.Key("wax"),Size=3,
                Url="https://www.curseforge.com/minecraft/mc-mods/candle/files/42",CurseForge=new CurseReference{Project=1,File=42}});
            imports.Files.Add(new PackFile{Path="mods/light.jar",Source="modrinth",Sha256=Files.Key("sun"),Size=3,
                Url="https://cdn.modrinth.com/data/light/versions/v/light.jar",CurseForge=new CurseReference{Project=2,File=43}});
            imports.Files.Add(new PackFile{Path="mods/lamp.jar",Source="asset",Sha256=Files.Key("led"),Size=3});
            imports.Files.Add(new PackFile{Path="mods/fire.jar",Source="manual",Sha256=Files.Key("hot"),Size=3});
            var importRoot=Directory.CreateDirectory(Path.Combine(root,"Instances","import-target")).FullName;
            File.Copy(Path.Combine(game,"minecraftinstance.json"),Path.Combine(importRoot,"minecraftinstance.json"));
            var importPath=Path.Combine(root,"missing-mods.json");
            File.WriteAllBytes(importPath,Signing.Sign(state,imports));
            d.Player(true);
            Descend(panel).OfType<TextBox>().Single().Text=importPath;
            Click("Preview invite");Wait();Render("curseforge-first-install");
            Check(Descend(panel).OfType<TextBlock>().Any(t=>t.Text.Contains("4 mods total")) &&
                Descend(panel).OfType<TextBlock>().Any(t=>t.Text.Contains("2 via CurseForge") &&
                    t.Text.Contains("1 bundled") && t.Text.Contains("1 manual")),"import breakdown counts each mod once");
            Click("Choose profile");d.Inspect(Profiles.Inspect(importRoot));Layout(1030,735);
            Click("Use this profile");Layout(1030,735);
            Click("Check for updates");Wait();Render("curseforge-missing");CheckAccessible("missing mods");
            Check(Descend(panel).OfType<TextBlock>().Any(t=>t.Text.Contains("candle.jar  ·  CurseForge import")),
                "review distinguishes launcher files from standalone manual downloads");
            Check(launcherImports==0 && !HasButton("Get through CurseForge") && HasButton("Locate files…") &&
                !HasButton("Install and link") && Descend(panel).OfType<TextBlock>().Any(t=>t.Text.Contains("1 mod through CurseForge")),
                "only the standalone manual download needs player input before installation");
            var tempMods=Directory.CreateDirectory(Path.Combine(root,"temporary","mods")).FullName;
            File.WriteAllText(Path.Combine(tempMods,"renamed.jar"),"wax");
            File.WriteAllText(Path.Combine(tempMods,"automatic.jar"),"sun");
            File.WriteAllText(Path.Combine(tempMods,"fire.jar"),"bad");
            File.WriteAllText(Path.Combine(tempMods,"fire.jar.disabled"),"hot");
            Directory.CreateDirectory(Path.Combine(tempMods,"nested"));
            File.WriteAllText(Path.Combine(tempMods,"nested","fire.jar"),"hot");
            var matches=Desktop.MatchModsFolder(tempMods,imports.Files,CancellationToken.None);
            Check(matches.Count==1 && matches[Files.Key("wax")]==Path.Combine(tempMods,"renamed.jar") &&
                !Directory.Exists(Path.Combine(importRoot,"mods")),"only exact, active top-level manual JARs are selected without installing");
            var candle=imports.Files.Single(f=>f.Path=="mods/candle.jar");
            Check(CurseForgeCache.Store(state,new List<PackFile>{candle},matches,CancellationToken.None),
                "store an exact launcher download for a later review");
            void ReviewLocalImport()
            {
                var review=d.ReviewInvite(importPath,CancellationToken.None);
                Wait(()=>review.IsCompleted);
                review.GetAwaiter().GetResult();
                Layout(1030,735);
            }
            ReviewLocalImport();
            Check(launcherImports==0 && !HasButton("Get through CurseForge") && HasButton("Locate files…") &&
                Descend(panel).OfType<TextBlock>().Any(t=>t.Text.Contains("candle.jar  ·  matched original")) &&
                !Directory.Exists(Path.Combine(importRoot,"mods")),"a new review uses the verified cache without prompting for a launcher import");

            // Exercise the real review and commit path with only the standalone launcher simulated.
            imports.Files.RemoveAll(f=>f.CurseForge==null);
            var light=imports.Files.Single(f=>f.Path=="mods/light.jar");
            light.Source="manual";
            light.Url="https://www.curseforge.com/minecraft/mc-mods/light/files/43";
            File.WriteAllBytes(importPath,Signing.Sign(state,imports));
            var instances=Path.Combine(root,"Instances");
            var importProfile=Profiles.Inspect(importRoot);
            string candlePath=Path.Combine(importRoot,candle.Path),lightPath=Path.Combine(importRoot,light.Path);
            string helper=null;
            void SimulateDownload(string zip,string contents)
            {
                helper=CurseForgeTemporaryTests.CreateImportedProfile(instances,zip,imports.Files);
                File.WriteAllText(Path.Combine(helper,light.Path),contents);
            }
            ReviewLocalImport();Render("curseforge-apply");CheckAccessible("automatic import");CheckPinned("automatic import");
            Check(launcherImports==0 && HasButton("Install and link") && !HasButton("Get through CurseForge") &&
                !HasButton("Save missing mods ZIP…") && !HasButton("Locate files…"),"automatic install is available without a separate fetch");
            Click("Manual options…");Layout(1030,735);
            Check(launcherImports==0 && HasButton("Save missing mods ZIP…") && HasButton("Use mods folder…") &&
                HasButton("Locate files…"),"manual fallback remains available without starting CurseForge");
            ReviewLocalImport();
            Click("Install and link");Wait();
            Check(launcherImports==0 && !Sync.Linked(state,importProfile) && !Directory.Exists(Path.Combine(importRoot,"mods")),
                "no launcher import or install before trusting the publisher");
            var gameLogs=Directory.CreateDirectory(Path.Combine(importRoot,"logs")).FullName;
            using(File.Open(Path.Combine(gameLogs,"latest.log"),FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                Descend(panel).OfType<CheckBox>().First().IsChecked=true;
                Click("Install and link");Wait();
                Check(launcherImports==0 && !Sync.Linked(state,importProfile) && !Directory.Exists(Path.Combine(importRoot,"mods")),
                    "a running game stops the import before submission");
            }
            ReviewLocalImport();
            submitImport=zip=>SimulateDownload(zip,"sun");
            Descend(panel).OfType<CheckBox>().First().IsChecked=true;
            Click("Install and link");Wait();Layout(1030,735);
            Check(launcherImports==1 && helper!=null && !Directory.Exists(helper) && Sync.Linked(state,importProfile) &&
                File.ReadAllText(candlePath)=="wax" && File.ReadAllText(lightPath)=="sun",
                "install and link combines the cache with one verified import and cleans up");

            // A later update reuses one sibling JAR. A failed import must leave both old files intact.
            var sibling=Directory.CreateDirectory(Path.Combine(instances,"old","mods")).FullName;
            File.Copy(Path.Combine(importRoot,"minecraftinstance.json"),Path.Combine(instances,"old","minecraftinstance.json"));
            string original=Path.Combine(sibling,"renamed.jar");
            File.WriteAllText(original,"bee");
            imports.Version=2;
            candle.Sha256=Files.Key("bee");candle.CurseForge.File=44;
            candle.Url="https://www.curseforge.com/minecraft/mc-mods/candle/files/44";
            light.Sha256=Files.Key("sky");light.CurseForge.File=45;
            light.Url="https://www.curseforge.com/minecraft/mc-mods/light/files/45";
            File.WriteAllBytes(importPath,Signing.Sign(state,imports));
            Click("Check for updates");Wait();Render("curseforge-update");
            Check(launcherImports==1 && HasButton("Apply update") && !HasButton("Get through CurseForge"),
                "checking a linked update does not contact the launcher");
            Click("Apply update");Wait();
            Check(launcherImports==1 && File.ReadAllText(lightPath)=="sun","apply requires fresh trust before fetching");
            submitImport=_=>throw new InvalidOperationException("CurseForge unavailable");
            Descend(panel).OfType<CheckBox>().First().IsChecked=true;
            Click("Apply update");Wait();Layout(1030,735);
            Check(launcherImports==2 && File.ReadAllText(candlePath)=="wax" && File.ReadAllText(lightPath)=="sun" &&
                HasButton("Save missing mods ZIP…") && HasButton("Use mods folder…") && HasButton("Locate files…"),
                "a failed import leaves the linked profile intact and exposes manual recovery");
            helper=null;
            submitImport=zip=>SimulateDownload(zip,"sky");
            Descend(panel).OfType<CheckBox>().First().IsChecked=true;
            Click("Apply update");Wait();Layout(1030,735);
            Check(launcherImports==3 && helper!=null && !Directory.Exists(helper) && File.ReadAllText(original)=="bee" &&
                File.ReadAllText(candlePath)=="bee" && File.ReadAllText(lightPath)=="sky",
                "one apply retries the import, reuses the sibling copy and installs both files");
            Click("Check for updates");Wait();Layout(1030,735);
            Check(launcherImports==3 && Descend(panel).OfType<TextBlock>().Any(t=>t.Text=="All files match"),
                "the completed update is recorded and the next check needs no import");

            // A long list shows the inner scrollbar; headers must line up with the narrowed rows.
            string many=Directory.CreateDirectory(Path.Combine(root,"many")).FullName;
            File.WriteAllText(Path.Combine(many,"minecraftinstance.json"),File.ReadAllText(Path.Combine(game,"minecraftinstance.json")));
            Directory.CreateDirectory(Path.Combine(many,"mods"));
            File.WriteAllText(Path.Combine(many,"mods","lantern.jar"),"synthetic many");
            Directory.CreateDirectory(Path.Combine(many,"config"));
            for(int i=0;i<12;i++)File.WriteAllText(Path.Combine(many,"config","shared-option-"+i.ToString("00")+".toml"),"value="+i);
            d.Creator();d.Inspect(Profiles.Inspect(many));Click("Use this profile");Click("Scan profile");Wait();Render("selection-many");
            var manyList=Descend(panel).OfType<ListBox>().Single();
            var manyScroller=Descend(manyList).OfType<ScrollViewer>().First();
            Check(manyScroller.ComputedVerticalScrollBarVisibility==Visibility.Visible,"long list shows a scrollbar");
            Check(Descend(manyList).OfType<ListBoxItem>().Count()>=4,"long list rows realized");
            var firstSelection=(Selection)manyList.Items[0];
            void CheckColumns(string view)
            {
                var headerGrid=panel.Children.OfType<Grid>().FirstOrDefault(g=>g.ColumnDefinitions.Count==4);
                var headers=headerGrid?.Children.OfType<TextBlock>().ToList()??new List<TextBlock>();
                Check(headers.Count==4 && new[]{"File","Size","Source","Bundle"}.All(name=>headers.Any(t=>t.Text==name)),view+" column labels");
                var firstRow=Descend(manyList).OfType<ListBoxItem>().First();
                var rowBlocks=Descend(firstRow).OfType<TextBlock>().ToList();
                var bundleBox=Descend(firstRow).OfType<CheckBox>().First(c=>c.Content is string s && s=="Bundle");
                var cells=new Dictionary<string,FrameworkElement>{
                    {"File",rowBlocks.First(t=>t.Text=="mods/lantern.jar")},
                    {"Size",rowBlocks.First(t=>t.Text==firstSelection.Size)},
                    {"Source",rowBlocks.First(t=>t.Text==firstSelection.Method)},
                    {"Bundle",bundleBox}
                };
                foreach(var header in headers)
                {
                    double headerX=header.TransformToAncestor(screen).Transform(new Point(0,0)).X;
                    double cellX=cells[header.Text].TransformToAncestor(screen).Transform(new Point(0,0)).X;
                    Check(Math.Abs(headerX-cellX)<=3,view+" header aligns "+header.Text+" header="+headerX+" cell="+cellX);
                }
            }
            CheckColumns("long list");
            Render("selection-many-narrow",860,610);
            CheckColumns("narrow long list");
            Check(manyScroller.ComputedVerticalScrollBarVisibility==Visibility.Visible,"narrow long list keeps a scrollbar");
            string exe=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"ModLink.exe");
            Check(new FileInfo(exe).Length<5000000,"portable download size");
            using(var extracted=System.Drawing.Icon.ExtractAssociatedIcon(exe))
                Check(extracted!=null && extracted.Width>=16,"executable icon");
            var packaged=Assembly.LoadFile(exe).GetType("ModLink.Desktop",true);
            const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
            using var instance=(IDisposable)Activator.CreateInstance(packaged,flags,null,new object[]{Path.Combine(root,"smoke")},null);
            var window=(Window)packaged.GetField("Window",flags).GetValue(instance);
            Check(window.FindName("Player") is Button && window.FindName("Creator") is Button,"packaged app loads both views");
            Check(window.Icon!=null,"packaged app icon loaded");
            Console.WriteLine("Desktop checks passed: "+checks);
        }
        static IEnumerable<DependencyObject> Descend(DependencyObject parent)
        {
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
            {
                var child=VisualTreeHelper.GetChild(parent,i);yield return child;
                foreach(var next in Descend(child))yield return next;
            }
        }
    }
}
