using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Automation;
using System.Windows.Threading;

namespace ModLink
{
    public sealed class LocalProfile
    {
        public Profile Profile { get; set; }
        public string Invite { get; set; }
    }

    public sealed class Preferences
    {
        public List<LocalProfile> Library { get; set; } = new List<LocalProfile>();
        public string ClientId { get; set; }
        public string AppSlug { get; set; }
        public bool DisableAppUpdates { get; set; }
    }

    public sealed class ReviewRowView
    {
        public Geometry Icon { get; set; }
        public Brush Tone { get; set; }
        public Brush LabelBrush { get; set; }
        public Brush TextBrush { get; set; }
        public string Label { get; set; }
        public string Subject { get; set; }
        public string Tooltip { get; set; }
    }

    // Every review row says its meaning in words and shows a different shape, so
    // color is never the only signal. High contrast keeps the same shapes in white.
    internal static class ReviewLook
    {
        static readonly Dictionary<string,string> Glyphs = new Dictionary<string,string> {
            {"Add","M7,2 H9 V7 H14 V9 H9 V14 H7 V9 H2 V7 H7 Z"},
            {"Repair","M7,2 H9 V7 H14 V9 H9 V14 H7 V9 H2 V7 H7 Z"},
            {"Update","M8,2 L14,9 H10.5 V14 H5.5 V9 H2 Z"},
            {"Remove","M2,7 H14 V9 H2 Z"},
            {"Conflict","M8,1 L15,14 H1 Z M7,5 H9 V10 H7 Z M7,11.5 H9 V13 H7 Z"},
            {"Overwrite","M2,4 H10 V1 L15,5 L10,9 V6 H2 Z M14,10 H6 V7 L1,11 L6,15 V12 H14 Z"},
            {"Keep","M2,8.4 L3.8,6.6 L6.6,9.4 L12.2,3 L14,4.8 L6.6,13 Z"},
            {"Adopt","M2,8.4 L3.8,6.6 L6.6,9.4 L12.2,3 L14,4.8 L6.6,13 Z"},
            {"Info","M8,2 A6,6 0 1 1 7.99,2 Z"}
        };
        static readonly Dictionary<string,string> Accents = new Dictionary<string,string> {
            {"Add","#B9F68C"},{"Repair","#B9F68C"},{"Update","#8FD3FF"},{"Remove","#FFB4A8"},
            {"Conflict","#FFCC8C"},{"Overwrite","#FFCC8C"},{"Keep","#AEBFCE"},{"Adopt","#C5B3FF"},{"Info","#AEBFCE"}
        };
        static readonly Dictionary<string,Geometry> CachedGlyphs = new Dictionary<string,Geometry>();
        static readonly Dictionary<string,Brush> CachedAccents = new Dictionary<string,Brush>();
        static readonly Brush NormalText = Frozen(0xDD,0xE6,0xEE), NormalLabel = Frozen(0xF4,0xF7,0xF8), ConflictLabel = Frozen(0xFF,0xCC,0x8C);
        static Brush Frozen(byte r,byte g,byte b)
        {
            var brush=new SolidColorBrush(Color.FromRgb(r,g,b));brush.Freeze();return brush;
        }
        public static ReviewRowView Present(ReviewItem item,bool highContrast=false)
        {
            string kind=item?.Kind??"Info";
            if(!Glyphs.ContainsKey(kind))kind="Info";
            Geometry icon;
            lock(CachedGlyphs)
            {
                if(!CachedGlyphs.TryGetValue(kind,out icon))
                {
                    icon=Geometry.Parse(Glyphs[kind]);icon.Freeze();CachedGlyphs[kind]=icon;
                }
            }
            Brush tone;
            if(highContrast){tone=Brushes.White;}
            else lock(CachedAccents)
            {
                if(!CachedAccents.TryGetValue(kind,out tone))
                {
                    tone=new SolidColorBrush((Color)ColorConverter.ConvertFromString(Accents[kind]));tone.Freeze();CachedAccents[kind]=tone;
                }
            }
            string path=item?.Path??"",detail=item?.Detail??"";
            string subject=string.IsNullOrEmpty(path)?detail:path+(string.IsNullOrEmpty(detail)?"":"  ·  "+detail);
            return new ReviewRowView {
                Icon=icon,Tone=tone,Label=kind,Subject=subject,Tooltip=subject,
                LabelBrush=highContrast?Brushes.White:kind=="Conflict"||kind=="Overwrite"?ConflictLabel:NormalLabel,
                TextBrush=highContrast?Brushes.White:NormalText
            };
        }
    }

    public static class Program
    {
        [STAThread]
        public static void Main()
        {
            try
            {
                ServicePointManager.SecurityProtocol=SecurityProtocolType.SystemDefault;
                var app = new Application();
                string state=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"ModLink");
                using var desktop=new Desktop(state);
                desktop.Window.ContentRendered+=desktop.OnAppReady;
                app.Run(desktop.Window);
            }
            catch(Exception e) { MessageBox.Show(e.GetBaseException().Message,"ModLink",MessageBoxButton.OK,MessageBoxImage.Error); }
        }
    }

    internal sealed partial class Desktop : IDisposable
    {
        internal readonly Window Window;
        readonly string state,preferences;
        readonly Preferences prefs;
        readonly StackPanel page;
        LocalProfile current;
        GitHub git;
        string section="Player";
        CancellationTokenSource running;
        readonly Action<string,CancellationToken> importMissing;
        internal Desktop(string stateRoot) : this(stateRoot,AppUpdates.Official(Registration("updateKey"))) {}

        internal Desktop(string stateRoot,AppUpdates appUpdates,Action<string,CancellationToken> importMissing=null)
        {
            updates=appUpdates;
            this.importMissing=importMissing ?? CurseForgeWindow.Submit;
            state=Path.GetFullPath(stateRoot);
            Policy.RejectLinks(state);
            preferences=Path.Combine(state,"preferences.json");
            prefs=File.Exists(preferences)?Json.Read<Preferences>(preferences):new Preferences();
            current=prefs.Library.FirstOrDefault(p=>Directory.Exists(p.Profile.Root));
            git=new GitHub(state,ClientId);
            using var resource=typeof(Desktop).Assembly.GetManifestResourceStream("ModLink.Main.xaml");
            Window=(Window)XamlReader.Load(resource);
            Get<TextBlock>("AppVersion").Text="Windows  ·  Preview "+AppUpdates.Current.ToString(3);
            using(var icon=typeof(Desktop).Assembly.GetManifestResourceStream("ModLink.ico"))
                if(icon!=null)Window.Icon=BitmapFrame.Create(icon,BitmapCreateOptions.None,BitmapCacheOption.OnLoad);
            Window.MaxHeight=Math.Max(Window.MinHeight,SystemParameters.WorkArea.Height);
            Window.MaxWidth=Math.Max(Window.MinWidth,SystemParameters.WorkArea.Width);
            page=Get<StackPanel>("Page");
            Get<Button>("Player").Click+=(_,__)=>{pendingInvite=null;Player();};
            Get<Button>("Creator").Click+=(_,__)=>{pendingInvite=null;Creator();};
            Get<Button>("Settings").Click+=(_,__)=>{pendingInvite=null;Settings();};
            Get<Button>("Add").Click+=(_,__)=>AddProfile();
            Get<Button>("Cancel").Click+=(_,__)=>running?.Cancel();
            Window.Closing+=(_,e)=>{ if (running!=null) { e.Cancel=true; running.Cancel(); Status("Finishing the current file operation before closing."); } };
            Player();
        }

        public void Dispose(){updateCheck?.Cancel();git.Dispose();}
        static string Registration(string field)
        {
            using var resource=typeof(Desktop).Assembly.GetManifestResourceStream("ModLink."+field);
            if(resource==null)return "";
            using var reader=new StreamReader(resource);
            return reader.ReadToEnd().Trim();
        }
        string ClientId=>prefs.ClientId??Environment.GetEnvironmentVariable("MODLINK_GITHUB_CLIENT_ID")??Registration("client");
        string AppSlug=>prefs.AppSlug??Environment.GetEnvironmentVariable("MODLINK_GITHUB_APP_SLUG")??Registration("slug");
        void Save()=>Json.Write(preferences,prefs);
        internal T Get<T>(string name) where T:class => (T)Window.FindName(name);
        static Brush Color(string hex) => (Brush)new BrushConverter().ConvertFromString(hex);
        static readonly Brush White=Color("#F4F7F8"),Muted=Color("#B1C1D0"),Mint=Color("#B9F68C"),Gold=Color("#FFCC8C");
        static Thickness Gap(double after=10,double before=0)=>new Thickness(0,before,0,after);
        internal void Status(string message,bool warn=false)
        {
            if(!Window.Dispatcher.CheckAccess()){ Window.Dispatcher.BeginInvoke(new Action(()=>Status(message,warn)));return; }
            var text=Get<TextBlock>("Status");
            text.Text=message; text.ToolTip=message; text.Foreground=warn?Gold:Muted;
        }

        async Task Run(string label,Func<CancellationToken,Task> job)
        {
            if(running!=null)return;
            using var cts=new CancellationTokenSource();
            running=cts;
            Get<Grid>("Work").IsEnabled=false;
            Get<Button>("Cancel").Visibility=Visibility.Visible;
            var bar=Get<ProgressBar>("Progress");
            bar.Visibility=Visibility.Visible; bar.IsIndeterminate=true;
            Status(label);
            try
            {
                await job(cts.Token);
                if(Get<TextBlock>("Status").Text==label) Status("Ready");
            }
            catch(OperationCanceledException) { Status("Operation cancelled.",true); }
            catch(Exception e) { Status(e.GetBaseException().Message,true); }
            finally
            {
                running=null; Get<Grid>("Work").IsEnabled=true;
                Get<Button>("Cancel").Visibility=bar.Visibility=Visibility.Collapsed;
                bar.IsIndeterminate=false;
            }
        }

        bool Confirm(string prompt)=>MessageBox.Show(Window,prompt,"ModLink",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;
        void Guard(Action action)
        {
            try{action();}
            catch(Exception e){ Status(e.GetBaseException().Message,true); }
        }
        static TextBlock Text(string copy,double size=14,Brush brush=null,bool strong=false)
            =>new TextBlock{Text=copy,FontSize=size,Foreground=brush??Muted,FontWeight=strong?FontWeights.SemiBold:FontWeights.Normal,TextWrapping=TextWrapping.Wrap,Margin=Gap(9)};
        T Add<T>(T element) where T:UIElement { page.Children.Add(element);return element; }
        static StackPanel Stack(params UIElement[] children)
        {
            var result=new StackPanel();
            foreach(var child in children)result.Children.Add(child);
            return result;
        }
        static WrapPanel Row(params UIElement[] children)
        {
            var result=new WrapPanel{Margin=Gap(3,4)};
            foreach(var child in children)result.Children.Add(child);
            return result;
        }
        static Grid Pair(UIElement a,UIElement b)
        {
            var result=new Grid();
            result.ColumnDefinitions.Add(new ColumnDefinition());
            result.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(13)});
            result.ColumnDefinitions.Add(new ColumnDefinition());
            Grid.SetColumn(b,2);result.Children.Add(a);result.Children.Add(b);return result;
        }
        TextBox Field(string label,string value="")
        {
            var input=new TextBox{Text=value??"",Margin=Gap(11),MaxLength=2048};
            AutomationProperties.SetName(input,label);
            return input;
        }
        StackPanel Labeled(string name,TextBox input)=>Stack(Text(name,13,White,true),input);
        Button Btn(string name,Action action,bool primary=false)
        {
            var button=new Button{Content=name};
            if(primary)button.Style=(Style)Window.FindResource("Primary");
            button.Click+=(_,__)=>Guard(action);
            return button;
        }
        Button AsyncBtn(string name,string label,Func<CancellationToken,Task> job,bool primary=false)
            => Btn(name,()=>{_ = Run(label,job);},primary);
        Border Box(params UIElement[] children)=>new Border {
            Background=Color("#1F2831"),BorderBrush=Color("#34414D"),BorderThickness=new Thickness(1),
            CornerRadius=new CornerRadius(11),Padding=new Thickness(17,14,17,9),Margin=Gap(14,3),Child=Stack(children)
        };
        static ListBox Lines(IEnumerable<string> lines,double height=173,string name="File list")
        {
            var list=new ListBox{ItemsSource=lines.ToArray(),Height=height,FontFamily=new FontFamily("Consolas"),FontSize=13,Margin=Gap(12)};
            AutomationProperties.SetName(list,name);
            ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Auto);
            return list;
        }
        ListBox ReviewList(IEnumerable<ReviewItem> items,double height,string name)
        {
            bool highContrast=SystemParameters.HighContrast;
            var rows=items.Select(i=>ReviewLook.Present(i,highContrast)).ToList();
            var list=new ListBox{ItemsSource=rows,ItemTemplate=(DataTemplate)Window.FindResource("ReviewRow"),Height=height,Margin=Gap(12)};
            AutomationProperties.SetName(list,name);
            ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Disabled);
            var style=new Style(typeof(ListBoxItem),(Style)Window.FindResource(typeof(ListBoxItem)));
            style.Setters.Add(new Setter(FrameworkElement.ToolTipProperty,new Binding("Tooltip")));
            style.Setters.Add(new Setter(AutomationProperties.NameProperty,new Binding("Subject")));
            list.ItemContainerStyle=style;
            return list;
        }
        internal static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
        {
            int count=VisualTreeHelper.GetChildrenCount(parent);
            for(int i=0;i<count;i++)
            {
                var child=VisualTreeHelper.GetChild(parent,i);
                yield return child;
                foreach(var next in Descendants(child))yield return next;
            }
        }
        static Grid FileColumnHeader()
        {
            var grid=new Grid{Margin=new Thickness(13,0,13,4)};
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(70)});
            grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(96)});
            grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(72)});
            void Head(string copy,int column,double left=0)
            {
                var label=Text(copy,12,Color("#AEBFCE"),true);
                label.Margin=new Thickness(left,0,0,0);label.TextWrapping=TextWrapping.NoWrap;
                Grid.SetColumn(label,column);grid.Children.Add(label);
            }
            Head("File",0,23);Head("Size",1);Head("Source",2);Head("Bundle",3);
            return grid;
        }
        static Grid Placeholder(TextBox input,string example)
        {
            var hint=new TextBlock{Text=example,Foreground=Color("#7D93A5"),FontSize=13,FontStyle=FontStyles.Italic,
                Margin=new Thickness(13,0,12,0),VerticalAlignment=VerticalAlignment.Center,IsHitTestVisible=false,
                TextTrimming=TextTrimming.CharacterEllipsis,TextWrapping=TextWrapping.NoWrap};
            AutomationProperties.SetName(hint,"Example invite");
            void Sync()=>hint.Visibility=string.IsNullOrEmpty(input.Text)?Visibility.Visible:Visibility.Collapsed;
            input.TextChanged+=(_,__)=>Sync();
            var wrapper=new Grid{Margin=input.Margin};
            input.Margin=new Thickness(0);
            wrapper.Children.Add(input);wrapper.Children.Add(hint);
            Sync();
            return wrapper;
        }
        void Pin(UIElement element)
        {
            Get<WrapPanel>("Actions").Children.Add(element);
            Get<Border>("ActionBar").Visibility=Visibility.Visible;
        }
        void Sidebar()
        {
            foreach(var name in new[]{"Player","Creator","Settings"})
            {
                var button=Get<Button>(name);
                button.Background=name==section?Color("#25372E"):Brushes.Transparent;
                button.Foreground=name==section?Mint:Muted;
            }
            var library=Get<StackPanel>("Library");
            library.Children.Clear();
            foreach(var item in prefs.Library)
            {
                var profile=item.Profile;
                var button=Btn(profile.Name,()=>{current=item;pendingInvite=null;if(section=="Creator") Creator();else Player();});
                button.Style=(Style)Window.FindResource("Nav");
                button.Padding=new Thickness(13,9,7,6);
                button.ToolTip=profile.Root;
                var name=Text(profile.Name,14,White,true);
                name.TextWrapping=TextWrapping.NoWrap;name.TextTrimming=TextTrimming.CharacterEllipsis;name.Margin=Gap(3);
                var hint=Text(Directory.Exists(profile.Root)?profile.Launcher+"  ·  "+profile.Minecraft:"Game folder missing",12);
                hint.Margin=Gap(3);
                button.Content=Stack(name,hint);
                AutomationProperties.SetName(button,profile.Name);
                button.HorizontalContentAlignment=HorizontalAlignment.Stretch;
                if(item==current)button.Background=Color("#29333D");
                library.Children.Add(button);
            }
            if(prefs.Library.Count==0)
            {
                var hint=Text("Add an existing profile to keep using your own launcher.",13);
                hint.Margin=new Thickness(14,4,8,10);library.Children.Add(hint);
            }
        }
        void Begin(string tab,string title,string hint)
        {
            section=tab;page.Children.Clear();Get<WrapPanel>("Actions").Children.Clear();Get<Border>("ActionBar").Visibility=Visibility.Collapsed;
            Sidebar();Get<ScrollViewer>("Scroll").ScrollToTop();
            Add(Text(tab=="Player"?"PLAYER":tab=="Creator"?"PUBLISHER":"PREFERENCES",12,Mint,true));
            Add(Text(title,29,White,true)); Add(Text(hint,14));
            Status("Ready");
        }
        static string Folder(string description,bool allowCreate=false)
        {
            using var picker=new System.Windows.Forms.FolderBrowserDialog {
                Description=description, ShowNewFolderButton=allowCreate
            };
            return picker.ShowDialog()==System.Windows.Forms.DialogResult.OK?picker.SelectedPath:null;
        }
        void OpenUrl(string url)
        {
            if (!Policy.ValidWebUrl(url)) throw new InvalidDataException("Only https web links can be opened.");
            Process.Start(new ProcessStartInfo(url){UseShellExecute=true});
        }
        static string Details(Profile p)=>"Minecraft "+p.Minecraft+"   ·   "+p.Loader+" "+p.LoaderVersion+"   ·   "+p.Launcher;
        static bool Blank(string s)=>string.IsNullOrWhiteSpace(s);
        Profile Recheck(Profile original)
        {
            var p=Profiles.Inspect(original.Root)??Profiles.Custom(original.Root);
            if(p.Locked || p.Launcher!=original.Launcher || !string.Equals(original.Root,p.Root,StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Profile changed or became managed. Check the selected game folder.");
            if(Blank(p.Minecraft))p.Minecraft=original.Minecraft;
            if(Blank(p.Loader))p.Loader=original.Loader;
            if(Blank(p.LoaderVersion))p.LoaderVersion=original.LoaderVersion;
            if(p.Minecraft!=original.Minecraft || p.Loader!=original.Loader || p.LoaderVersion!=original.LoaderVersion)
                throw new InvalidOperationException("The Minecraft or loader version changed. Add the profile again to refresh it.");
            return p;
        }

        void AddProfile()
        {
            Begin(section=="Creator"?"Creator":"Player","Add a profile","Keep your existing game folder. Close Minecraft before changing files.");
            Add(Box(Text("Already have a pack?",18,White,true),
                Text("Choose its game folder directly or find profiles in a launcher’s instances folder. Only a profile you select will be remembered."),
                Row(Btn("Choose game folder",()=>Choose(false),true),Btn("Find profiles",()=>Choose(true)))));
            Add(Box(Text("Starting from an invite?",18,White,true),
                Text("Open the invite first to see the Minecraft and loader versions. Create a new custom profile with those versions in your launcher. Select its folder here and ModLink will install the pack there."),
                Row(Btn("Enter an invite",()=>Player(true)))));
            Add(Text("Managed packs keep their original update source. Choose an editable profile. Close Modrinth before reading profiles stored in its local database.",13));
            Add(Row(Btn("Back",()=>{pendingInvite=null;Back();})));
        }
        void Back(){if(section=="Creator")Creator();else Player();}
        void Choose(bool discover)
        {
            string path=Folder(discover?"Choose a launcher’s instances or profiles folder":"Choose one Minecraft game folder");
            if(path==null)return;
            if(!discover){Inspect(Profiles.Inspect(path)??Profiles.Custom(path));return;}
            _=Run("Looking for profiles…",async token=>{
                var found=await Task.Run(()=>Profiles.Discover(path),token);
                Begin(section,"Select a profile",path);
                if(found.Count==0)Add(Text("No launcher profiles found. Try choosing one game folder directly.",14,Gold));
                foreach(var p in found)
                {
                    var b=Btn(p.Name,()=>Inspect(p));
                    b.Content=Stack(Text(p.Name,15,White,true),Text(Details(p)+(p.Locked?"   ·   Managed":""),12,p.Locked?Gold:Muted));
                    AutomationProperties.SetName(b,p.Name);
                    b.HorizontalContentAlignment=HorizontalAlignment.Left;b.ToolTip=p.Root;Add(b);
                }
                Add(Row(Btn("Back",AddProfile)));
            });
        }

        internal void Inspect(Profile profile)
        {
            Begin(section,"Confirm profile",profile.Root);
            if(profile.Locked)
            {
                Add(Text("This profile is managed by "+profile.Launcher+". Choose an editable profile to avoid interfering with its official updates.",15,Gold));
                Add(Row(Btn("Back",AddProfile)));return;
            }
            var mc=Field("Minecraft version",profile.Minecraft);
            var loader=Field("Loader",profile.Loader);
            var version=Field("Loader version",profile.LoaderVersion);
            mc.IsReadOnly=!Blank(mc.Text);loader.IsReadOnly=!Blank(loader.Text);version.IsReadOnly=!Blank(version.Text);
            Add(Box(Text(profile.Name+"  ·  "+profile.Launcher,18,White,true),
                Text("Fill in any missing versions from your launcher. These must match the publisher’s profile."),
                Labeled("Minecraft version",mc),Pair(Labeled("Loader (e.g. forge)",loader),Labeled("Exact loader version",version))));
            Add(Row(Btn("Use this profile",()=>{
                if(Blank(mc.Text)||Blank(loader.Text)||Blank(version.Text))throw new InvalidOperationException("Fill in all three versions.");
                profile.Minecraft=mc.Text.Trim();profile.Loader=loader.Text.Trim().ToLowerInvariant();profile.LoaderVersion=version.Text.Trim();
                current=prefs.Library.FirstOrDefault(f=>string.Equals(f.Profile.Root,profile.Root,StringComparison.OrdinalIgnoreCase));
                if(current==null){current=new LocalProfile();prefs.Library.Add(current);}
                current.Profile=profile;
                if(!Blank(current.Invite))pendingInvite=null;
                Save();Back();
            },true),Btn("Cancel",AddProfile)));
        }
    }
}
