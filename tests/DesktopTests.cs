using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows;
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
            using var d=new Desktop(state);
            int checks=0;
            void Check(bool ok,string message) {if(!ok)throw new Exception("Desktop: "+message);checks++;}
            var panel=d.Get<StackPanel>("Page");
            void Render(string name,int w=1030,int h=735)
            {
                var element=(FrameworkElement)d.Window.Content;
                element.Measure(new Size(w,h));element.Arrange(new Rect(0,0,w,h));element.UpdateLayout();
                var bmp=new RenderTargetBitmap(w,h,96,96,PixelFormats.Pbgra32);
                bmp.Render(element);
                var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bmp));
                using var file=File.Create(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,name+".png"));
                png.Save(file);
                Check(panel.Children.Count>2 && panel.ActualWidth>400 && panel.ActualWidth<w,"layout "+name);
            }
            T Find<T>(string name) where T:ContentControl=>
                Descend(panel).OfType<T>().First(v=>v.Content?.ToString()==name);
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
            Render("player");
            d.Get<Button>("Creator").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Render("creator");
            d.Settings();Render("settings",850,590);
            var game=Directory.CreateDirectory(Path.Combine(root,"test")).FullName;
            File.WriteAllText(Path.Combine(game,"minecraftinstance.json"),"{\"name\":\"Lantern Lake\",\"gameVersion\":\"1.20.1\",\"isUnlocked\":true,\"baseModLoader\":{\"name\":\"forge-47.4.0\"}}");
            Directory.CreateDirectory(Path.Combine(game,"mods"));
            File.WriteAllText(Path.Combine(game,"mods","lantern.jar"),"synthetic");
            Directory.CreateDirectory(Path.Combine(game,"config"));
            File.WriteAllText(Path.Combine(game,"config","camp.json"),"{}");
            var profile=Profiles.Inspect(game);
            d.Player();d.Inspect(profile);Render("confirm");
            Click("Use this profile");Render("linked");
            d.Creator();Render("publish");
            Click("Scan profile");Wait();Render("selection");
            var list=Descend(panel).OfType<ListBox>().Single();
            Check(list.Items.Count==2,"file inventory");
            var boxes=Descend(list).OfType<CheckBox>().ToList();
            Check(boxes.Count==4,"file toggles");
            boxes[1].IsChecked=true;
            Check(((Selection)list.Items[0]).Bundle,"bundle binding");
            Click("Select visible");
            var fields=Descend(panel).OfType<TextBox>().ToList();
            fields[2].Text="Creator";
            Click("Review release");Wait();Render("release");
            Check(Find<Button>("Save local release")!=null,"local publisher ready");
            var m=Publisher.Prepare(profile,"lake","Lantern Lake","Creator",1,"Added new lanterns.",Publisher.Restore(Profiles.Inventory(profile),null).Select(r=>{r.Bundle=r.Include=true;return r;}),CancellationToken.None);
            var folder=Publisher.Export(state,profile,m,root,CancellationToken.None);
            Publisher.Save(state,profile,m,"",Publisher.Restore(Profiles.Inventory(profile),m));
            File.WriteAllText(Path.Combine(game,"config","next.toml"),"example=true");
            d.Creator();Click("Scan profile");Wait();Render("next-release");
            var newFiles=Find<CheckBox>("Show only new files since the last release (1)");
            newFiles.IsChecked=true;
            newFiles.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            var filtered=Descend(panel).OfType<ListBox>().Single();
            Check(filtered.Items.Count==1 && ((Selection)filtered.Items[0]).Path=="config/next.toml" &&
                !((Selection)filtered.Items[0]).Include,"review only additions without selecting them");
            Click("Select visible");
            Check(((Selection)filtered.Items[0]).Include,"opt into new files from the filtered list");
            string subscriber=Directory.CreateDirectory(Path.Combine(root,"target")).FullName;
            File.WriteAllText(Path.Combine(subscriber,"minecraftinstance.json"),File.ReadAllText(Path.Combine(game,"minecraftinstance.json")).Replace("Lantern Lake","New profile"));
            var path=Path.Combine(folder,"pack.json");
            d.Player(true);
            Descend(panel).OfType<TextBox>().Single().Text=path;
            Click("Preview invite");Wait();
            Check(Descend(panel).OfType<TextBlock>().Any(t=>t.Text=="Choose a compatible profile"),"preview with another profile selected");
            Click("Choose profile");d.Inspect(Profiles.Inspect(subscriber));Render("second");Click("Use this profile");Render("selected");
            Check(Descend(panel).OfType<TextBox>().Single().Text==path,"preview retained for new profile");
            Click("Check for updates");Wait();Render("install");
            Click("Install and link");Wait();
            Check(!File.Exists(Path.Combine(subscriber,"mods","lantern.jar")),"trust required");
            Descend(panel).OfType<CheckBox>().First().IsChecked=true;
            Click("Install and link");Wait();Render("installed");
            Check(File.Exists(Path.Combine(subscriber,"mods","lantern.jar")),"installed via desktop");
            Check(File.Exists(Path.Combine(subscriber,"config","camp.json")),"config installed via desktop");
            Check(Descend(panel).OfType<TextBox>().Single().Text==path,"invite carried over");
            Click("Check for updates");Wait();Render("current");
            Check(Descend(panel).OfType<TextBlock>().Any(t=>t.Text=="All files match"),"no-op review");
            string exe=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"ModLink.exe");
            Check(new FileInfo(exe).Length<5000000,"portable download size");
            var packaged=Assembly.LoadFile(exe).GetType("ModLink.Desktop",true);
            const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
            using var instance=(IDisposable)Activator.CreateInstance(packaged,flags,null,new object[]{Path.Combine(root,"smoke")},null);
            var window=(Window)packaged.GetField("Window",flags).GetValue(instance);
            Check(window.FindName("Player") is Button && window.FindName("Creator") is Button,"packaged app loads both views");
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
