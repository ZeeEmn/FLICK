using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Forms=System.Windows.Forms;

namespace Flick;

internal sealed class App : System.Windows.Application
{
    private Forms.NotifyIcon? tray;
    private HudWindow? hud;
    private void UpdateHud(){if(hud is not null&&shell is not null&&engine is not null){var settings=shell.Preferences;var recorder=shell.Recorder;bool recording=recorder.Active;hud.Update(settings.HudEnabled,settings.HudPosition,engine.Active,recording?recorder.MicrophoneLive:engine.MicrophoneLive,recording?recorder.ActiveDisplayName:engine.ActiveDisplayName,recording);if(tray is not null)tray.Text=recording?"FLICK - recording screen":engine.Active?"FLICK - replay recording":"FLICK - replay paused";}}
    private void AudioStateChanged()=>Dispatcher.BeginInvoke(UpdateHud);
    private void ThemeSystemChanged(object sender,Microsoft.Win32.UserPreferenceChangedEventArgs args)=>Dispatcher.BeginInvoke(ThemePalette.SystemChanged);
    private Shell? shell;
    private ReplayEngine? engine;
    private Mutex? instance;
    private HwndSource? messages;
    [DllImport("user32.dll",SetLastError=true)] private static extern bool RegisterHotKey(IntPtr hwnd,int id,uint modifiers,uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hwnd,int id);
    [STAThread]
    public static int Main(string[] args)
    {
        try{SecurityBootstrap.Initialize();var app=new App();CrashLog.Attach(app);app.Run();return 0;}catch(Exception e){CrashLog.Write("Closed by an error: "+e);MessageBox.Show(e.Message,"FLICK could not start");return 1;}
    }
    // Versions before 1.4.0 use a different mutex, so also look for the program itself.
    private static bool OtherInstanceRunning()
    {
        using var current=Process.GetCurrentProcess();
        bool found=false;
        foreach(var process in Process.GetProcessesByName("FLICK"))
            using(process)found|=process.Id!=current.Id&&process.SessionId==current.SessionId;
        return found;
    }
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        instance=new Mutex(true,"Local\\FLICK.Application",out bool created);
        if(!created||OtherInstanceRunning()){MessageBox.Show("FLICK is already running. Exit the older tray instance before launching this version.","FLICK");Shutdown();return;}
        ShutdownMode=ShutdownMode.OnExplicitShutdown;
        CrashLog.Write("Started FLICK "+UpdateChecker.DisplayVersion);
        engine=new ReplayEngine();
        shell=new Shell(engine,()=>Shutdown());
        hud=new HudWindow();shell.ViewSettingsChanged+=UpdateHud;engine.AudioChanged+=AudioStateChanged;UpdateHud();Microsoft.Win32.SystemEvents.UserPreferenceChanged+=ThemeSystemChanged;
        messages=new HwndSource(new HwndSourceParameters("FLICK hotkeys"){Width=0,Height=0,WindowStyle=0});
        messages.AddHook(MessageHook);
        shell.ShortcutApplyRequested+=SetShortcuts;
        shell.ShortcutCaptureStateChanged+=listening=>{if(messages is null)return;if(listening)ClearShortcuts();else SetShortcuts(shell.Shortcuts);};
        SetShortcuts(shell.Shortcuts);
        var menu=new Forms.ContextMenuStrip();
        menu.Items.Add("Open FLICK Home",null,(_,_)=>shell.ShowHome());
        var replayMenuItem=menu.Items.Add("FLICK It",null,async(_,_)=>await shell.SaveClipAsync());
        replayMenuItem.Enabled=shell.CanSaveReplay;menu.Opening+=(_,_)=>replayMenuItem.Enabled=shell.CanSaveReplay;
        var recordMenuItem=menu.Items.Add("Start recording",null,async(_,_)=>await shell.ToggleRecordingAsync());
        menu.Opening+=(_,_)=>recordMenuItem.Text=shell.Recorder.Active?"Stop recording":"Start recording";
        menu.Items.Add("Open clips folder",null,(_,_)=>Shell.OpenFolder());
        menu.Items.Add("Exit",null,async(_,_)=>{if(shell.UpdateInstalling)return;await shell.StopBeforeExitAsync();Shutdown();});
        tray=new Forms.NotifyIcon{Text="FLICK - replay paused",Icon=new System.Drawing.Icon(Path.Combine(AppContext.BaseDirectory,"Assets","flick.ico")),Visible=true,ContextMenuStrip=menu};

        string? notifiedClip=null;bool notifiedUpdate=false;shell.SavedClipNotification+=path=>notifiedClip=path;
        tray.BalloonTipClicked+=async(_,_)=>{if(notifiedUpdate)shell.OpenFoundUpdate();else if(notifiedClip is {} path)await shell.OpenSavedClipAsync(path);else shell.ShowHome();};
        shell.NotificationRequested+=message=>{notifiedUpdate=false;tray.ShowBalloonTip(5000,"FLICK",message,Forms.ToolTipIcon.Info);};
        shell.UpdateFound+=message=>{if(tray is not null&&SilentNotice.Show(tray,"FLICK update",message))notifiedUpdate=true;};
        engine.Changed+=message=>Dispatcher.BeginInvoke(()=>
        {
            UpdateHud();
        });
        shell.Recorder.Changed+=()=>Dispatcher.BeginInvoke(UpdateHud);
        var showPatchNotes=PatchNotes.Prepare();
        _=shell.BeginBackgroundAsync();
        shell.ShowHome();
        if(UpdateInstaller.ReadResult() is {} installResult)
            Dispatcher.BeginInvoke(()=>shell.ShowUpdateWindow(new UpdateResult(UpdateState.Unavailable,installResult)));
        if(showPatchNotes is not null)Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,showPatchNotes);
        shell.StartUpdateChecks();
    }
    private void ClearShortcuts(){if(messages is not null)for(int id=1;id<=Shell.ShortcutCount;id++)UnregisterHotKey(messages.Handle,id);}
    // Order: overlay, FLICK It, screenshot, quick clip, record. Returns which ones Windows accepted. An empty one is switched off.
    private bool[] SetShortcuts(string[] shortcuts)
    {
        var accepted=new bool[shortcuts.Length];
        if(messages is null||shell is null)return accepted;
        ClearShortcuts();
        for(int i=0;i<shortcuts.Length;i++)
        {
            if(shortcuts[i].Length==0){accepted[i]=true;continue;}
            var key=ParseShortcut(shortcuts[i]);
            accepted[i]=RegisterHotKey(messages.Handle,i+1,key.Modifiers|0x4000,key.Key);
        }
        shell.SetHotkeyState(accepted);
        return accepted;
    }
    private static (uint Modifiers,uint Key) ParseShortcut(string value)=>Shortcut.Parse(value);
    private IntPtr MessageHook(IntPtr hwnd,int msg,IntPtr wParam,IntPtr lParam,ref bool handled)
    {
        if(msg==0x0312 && shell is not null)
        {
            handled=true;
            if(wParam.ToInt32()==1)shell.ToggleOverlay();
            else if(wParam.ToInt32()==2)_=shell.SaveClipAsync();
            else if(wParam.ToInt32()==3)_=shell.SaveScreenshotAsync();
            else if(wParam.ToInt32()==4)_=shell.SaveClipAsync(shell.Preferences.QuickSeconds);
            else if(wParam.ToInt32()==5)_=shell.ToggleRecordingAsync();
        }
        return IntPtr.Zero;
    }
    protected override void OnExit(ExitEventArgs e)
    {
        if(engine is not null)engine.AudioChanged-=AudioStateChanged;if(shell is not null)shell.ViewSettingsChanged-=UpdateHud;Microsoft.Win32.SystemEvents.UserPreferenceChanged-=ThemeSystemChanged;hud?.Close();tray?.Dispose();
        if(messages is not null){ClearShortcuts();messages.RemoveHook(MessageHook);messages.Dispose();messages=null;}
        if(engine is not null)CrashLog.Write("Exited normally");
        shell?.Release();shell?.Recorder.Dispose();engine?.Dispose();instance?.Dispose();base.OnExit(e);
    }
}
