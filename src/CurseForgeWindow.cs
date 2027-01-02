using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Automation;

namespace ModLink
{
    // CurseForge has no documented batch-import URI for a private manifest.
    // Use its English Windows import controls only after the player requests it.
    // No global keyboard/mouse input, clipboard changes, or prompt acceptance.
    internal static class CurseForgeWindow
    {
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hwnd,uint command);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint pid);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr hwnd,int command);
        const int ShowNoActivate=4, MinimizeNoActivate=7;
        const uint Owner=4;
        const string Fallback=" Open Minecraft → My Library in CurseForge, close any dialogs and try again, or use Save missing mods ZIP.";

        static AutomationElement Unique(AutomationElement root,ControlType role,string name=null,string id=null)
        {
            if(root==null)return null;
            Condition condition=new PropertyCondition(AutomationElement.ControlTypeProperty,role);
            if(name!=null)condition=new AndCondition(condition,new PropertyCondition(AutomationElement.NameProperty,name));
            if(id!=null)condition=new AndCondition(condition,new PropertyCondition(AutomationElement.AutomationIdProperty,id));
            var all=root.FindAll(TreeScope.Descendants,condition);
            return all.Count==1 ? all[0] : null;
        }

        static AutomationElement Await(Func<AutomationElement> get,CancellationToken token,string hint,int seconds=12)
        {
            var watch=Stopwatch.StartNew();
            do
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var control=get();
                    if(control!=null && control.Current.IsEnabled && !control.Current.IsOffscreen)return control;
                }
                catch(ElementNotAvailableException) { } // The launcher replaces its page on navigation.
                token.WaitHandle.WaitOne(350);
            } while(watch.Elapsed.TotalSeconds<seconds);
            token.ThrowIfCancellationRequested();
            throw new InvalidOperationException(hint+Fallback);
        }

        static void Invoke(AutomationElement button,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if(button==null || !button.Current.IsEnabled || button.Current.IsOffscreen ||
                !button.TryGetCurrentPattern(InvokePattern.Pattern,out var action))
                throw new InvalidOperationException("Couldn’t use the CurseForge control."+Fallback);
            ((InvokePattern)action).Invoke();
        }

        static AutomationElement MainWindow(string exe)
        {
            IntPtr handle=IntPtr.Zero;
            foreach(var process in Process.GetProcessesByName("CurseForge"))
            using(process)
            {
                try
                {
                    var hwnd=process.MainWindowHandle;
                    if(hwnd==IntPtr.Zero || process.MainWindowTitle!="CurseForge" ||
                        !string.Equals(process.MainModule.FileName,exe,StringComparison.OrdinalIgnoreCase))continue;
                    if(handle!=IntPtr.Zero)throw new IOException("Multiple CurseForge windows are open."+Fallback);
                    handle=hwnd;
                }
                catch(Win32Exception) { }
                catch(InvalidOperationException) { }
            }
            return handle==IntPtr.Zero ? null : AutomationElement.FromHandle(handle);
        }

        static AutomationElement Picker(AutomationElement window,IntPtr main,int processId)
        {
            var dialogs=window.FindAll(TreeScope.Children,new PropertyCondition(AutomationElement.ClassNameProperty,"#32770"));
            if(dialogs.Count!=1)return null;
            var picker=dialogs[0];
            var handle=new IntPtr(picker.Current.NativeWindowHandle);
            if(handle==IntPtr.Zero || handle==main || GetWindow(handle,Owner)!=main ||
                GetWindowThreadProcessId(handle,out var pid)==0 || pid!=processId)return null;
            return picker.Current.Name=="Select File" ? picker : null;
        }

        static bool ZipSelected(AutomationElement filter)
        {
            const string label="Zip file (*.zip)";
            if(filter.TryGetCurrentPattern(ValuePattern.Pattern,out var value) &&
                ((ValuePattern)value).Current.Value==label)return true;
            if(!filter.TryGetCurrentPattern(SelectionPattern.Pattern,out var pattern))return false;
            var selected=((SelectionPattern)pattern).Current.GetSelection();
            return selected.Length==1 && selected[0].Current.Name==label;
        }

        internal static void Submit(string path,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            string exe=Profiles.InstalledApplication(@"CurseForge Windows\CurseForge.exe");
            if(exe==null)throw new InvalidOperationException("The standalone CurseForge Windows app wasn’t found. Use Save missing mods ZIP.");
            var window=MainWindow(exe);
            bool started=window==null;
            if(started)
            {
                Process.Start(new ProcessStartInfo(exe){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(exe)})?.Dispose();
                window=Await(()=>MainWindow(exe),token,"Couldn’t open CurseForge.",35);
            }
            // The Electron accessibility tree does not advance while minimized.
            // Show without activating, and put our window back once the native
            // picker accepts the ZIP. Never minimize an actionable prompt.
            var hwnd=new IntPtr(window.Current.NativeWindowHandle);
            bool putBack=started || IsIconic(hwnd);
            if(IsIconic(hwnd))ShowWindowAsync(hwnd,ShowNoActivate);
            int pid=window.Current.ProcessId;
            if(!window.Current.IsEnabled || Picker(window,hwnd,pid)!=null)
                throw new InvalidOperationException("CurseForge has an open dialog."+Fallback);

            AutomationElement Library() => Unique(window,ControlType.Hyperlink,"My Library");
            Await(()=>Unique(window,ControlType.Edit,"Search for Minecraft projects...","search-addons"),
                token,"Couldn’t find Minecraft in the English launcher.");
            if(Unique(window,ControlType.Window,id:"import-profile-modal")!=null)
                throw new InvalidOperationException("An import is already open."+Fallback);
            if(Unique(window,ControlType.Button,"Import")==null)
                Invoke(Await(Library,token,"Couldn’t find My Library."),token);
            var start=Await(()=>Unique(window,ControlType.Button,"Create Group")!=null ?
                Unique(window,ControlType.Button,"Import") : null,token,"Couldn’t find Minecraft’s Import button.");
            Invoke(start,token);
            var modal=Await(()=>Unique(window,ControlType.Window,"Import Profile","import-profile-modal"),
                token,"Couldn’t open Import Profile.");
            var choose=Await(()=>Unique(modal,ControlType.Button,"Choose .zip file"),token,"Missing ZIP import control.");
            if(!window.Current.IsEnabled || Picker(window,hwnd,pid)!=null)throw new InvalidOperationException("A dialog opened."+Fallback);
            Invoke(choose,token);
            var picker=Await(()=>Picker(window,hwnd,pid),token,"Couldn’t identify the new CurseForge file picker.");
            var filter=Await(()=>Unique(picker,ControlType.ComboBox,id:"1136"),token,"Missing file type selector.");
            var edit=Await(()=>Unique(picker,ControlType.Edit,id:"1148"),token,"Missing file name field.");
            var filename=(ValuePattern)edit.GetCurrentPattern(ValuePattern.Pattern);
            if(!ZipSelected(filter) || !string.IsNullOrEmpty(filename.Current.Value) || filename.Current.IsReadOnly)
                throw new InvalidOperationException("The picker was already in use or did not request a ZIP."+Fallback);
            token.ThrowIfCancellationRequested();
            filename.SetValue(path);
            var open=Await(()=>Unique(picker,ControlType.Button,"Open","1"),token,"Missing Open button.");
            var current=Picker(window,hwnd,pid);
            if(current==null || !Automation.Compare(picker,current) || filename.Current.Value!=path ||
                !ZipSelected(filter) || !File.Exists(path))
                throw new InvalidOperationException("The selected ZIP or the file picker changed."+Fallback);
            Invoke(open,token);
            // A submitted import belongs to the launcher. Ignore any post-submit
            // window errors and let the caller watch the files, never resubmit.
            if(!putBack)return;
            try
            {
                for(int i=0;i<25 && !token.IsCancellationRequested;i++)
                {
                    if(window.Current.IsEnabled && Picker(window,hwnd,pid)==null &&
                        Unique(window,ControlType.Window,id:"import-profile-modal")==null)
                    {
                        if(GetWindowThreadProcessId(hwnd,out var owner)!=0 && owner==pid &&
                            window.FindFirst(TreeScope.Descendants,new PropertyCondition(
                                AutomationElement.ControlTypeProperty,ControlType.Window))==null)
                            ShowWindowAsync(hwnd,MinimizeNoActivate);
                        return;
                    }
                    token.WaitHandle.WaitOne(100);
                }
            }
            catch(Exception e) when(e is InvalidOperationException || e is ElementNotAvailableException || e is COMException) { }
        }
    }
}
