using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace ModLink
{
    // Only official packages embed this public key. Nothing in a profile,
    // publisher session or saved preference can select the app update source.
    internal sealed class AppUpdates
    {
        internal static readonly Version Current=typeof(Program).Assembly.GetName().Version;
        internal readonly Func<CancellationToken,Task<AppUpdate>> Fetch;
        internal readonly Action<AppUpdate> Install;
        internal readonly Action Cleanup;

        internal AppUpdates(Func<CancellationToken,Task<AppUpdate>> fetch,Action<AppUpdate> install,Action cleanup)
        {
            Fetch=fetch;
            Install=install;
            Cleanup=cleanup;
        }

        internal static AppUpdates Official(string publicKey)
        {
            if(string.IsNullOrWhiteSpace(publicKey))return null;
            var installer=new Lazy<AppUpdateInstaller>(()=>
                new AppUpdateInstaller(typeof(Program).Assembly.Location,Current));
            return new AppUpdates(async token=>{
                using var feed=new UpdateFeed(publicKey);
                return await feed.CheckAsync(Current,token).ConfigureAwait(false);
            },update=>installer.Value.Install(update),()=>installer.Value.Cleanup());
        }
    }

    internal sealed partial class Desktop
    {
        readonly AppUpdates updates;
        CancellationTokenSource updateCheck;
        string updateStatus="No check yet this session.";
        bool installedUpdate;
        Button checkNow;
        TextBlock updateInfo;

        internal void OnAppReady(object sender,EventArgs args)
        {
            Window.ContentRendered-=OnAppReady;
            if(updates==null)return;
            // Clean a known previous executable only after this one rendered successfully.
            try { updates.Cleanup(); }
            catch(Exception) { updateStatus="Could not prepare updates. Check that ModLink is in a writable folder."; }
            if(!prefs.DisableAppUpdates)_=CheckAppAsync();
        }

        void AppUpdateSettings()
        {
            if(updates==null)
            {
                Add(Text("Local build · Automatic app updates are disabled.",13));
                return;
            }
            var auto=new CheckBox { Content="Automatically update ModLink on launch", IsChecked=!prefs.DisableAppUpdates };
            auto.Click+=(_,__)=>Guard(()=>{
                bool old=prefs.DisableAppUpdates;
                prefs.DisableAppUpdates=auto.IsChecked!=true;
                try { Save(); }
                catch { prefs.DisableAppUpdates=old;auto.IsChecked=!old;throw; }
                if(prefs.DisableAppUpdates)updateCheck?.Cancel();
            });
            checkNow=Btn("Check and install",()=>{_ = CheckAppAsync();});
            updateInfo=Text("",13);
            Add(Box(Text("ModLink "+AppUpdates.Current.ToString(3),17,White,true),auto,
                Text("Checks GitHub for signed app releases. Updates take effect next time you open ModLink. Packs update separately.",13),
                Row(checkNow),updateInfo));
            ShowUpdateStatus();
        }

        void ShowUpdateStatus()
        {
            if(checkNow==null)return;
            checkNow.IsEnabled=updateCheck==null && !installedUpdate;
            updateInfo.Text=updateStatus;
        }

        // This runs independently of the selected profile and its progress/cancel controls.
        internal async Task CheckAppAsync()
        {
            if(updates==null || updateCheck!=null || installedUpdate)return;
            using var check=new CancellationTokenSource();
            updateCheck=check;
            updateStatus="Checking for a new app version…";
            ShowUpdateStatus();
            try
            {
                var update=await Task.Run(()=>updates.Fetch(check.Token),check.Token);
                check.Token.ThrowIfCancellationRequested();
                if(update==null)
                {
                    updateStatus="No newer signed release found.";
                    return;
                }
                // Serialize the short local swap with closing the window and opting out.
                // No forced restart, even during a long-running publish or pack update.
                try { updates.Install(update); }
                catch(Exception)
                {
                    updateStatus="Could not install the update. Close other copies and use a writable local folder, then retry.";
                    AppNotice("App update paused. See Settings.",true);
                    return;
                }
                installedUpdate=true;
                updateStatus="ModLink "+update.Version+" installed. Reopen the app to use it.";
                AppNotice(updateStatus,false);
            }
            catch(OperationCanceledException) when(check.IsCancellationRequested)
            {
                updateStatus="App update check cancelled.";
            }
            catch(InvalidDataException)
            {
                updateStatus="The release could not be verified. Your current version is unchanged.";
                AppNotice("App update unverified. See Settings.",true);
            }
            catch(Exception)
            {
                updateStatus="Could not check for a signed update. Keep using ModLink and try again later.";
            }
            finally
            {
                updateCheck=null;
                ShowUpdateStatus();
            }
        }

        void AppNotice(string message,bool warning)
        {
            var notice=Get<TextBlock>("AppNotice");
            notice.Text=message;
            notice.Foreground=warning?Gold:Mint;
            notice.Visibility=Visibility.Visible;
        }
    }
}
