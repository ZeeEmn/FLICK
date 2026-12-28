using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace Flick;

// The Record section: an ordinary screen recording that takes the place of instant replay while it runs.
internal sealed partial class Shell
{
    private readonly ScreenRecorder recorder=new();
    private readonly DispatcherTimer recordClock=new(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(500)};
    private bool recordBusy,resumeReplay;
    internal ScreenRecorder Recorder=>recorder;
    private static string[] TabNames=>["Capture","Record","Clips","Settings"];
    private static string TabIcon(string name)=>name switch{"Capture"=>Glyph.Capture,"Record"=>Glyph.Record,"Clips"=>Glyph.Clips,_=>Glyph.Settings};
    private static string TabFor(string path)=>ClipCatalog.IsRecording(path)?"Record":"Clips";
    private bool CanChangeRecordSettings=>!recorder.Active&&!recordBusy&&!quitting;
    private void ApplyAudio(){engine.SetAudio(preferences.Desktop,preferences.Mic);recorder.SetAudio(preferences.Desktop,preferences.Mic,preferences.InputId);}

    private void InitializeRecording()
    {
        void OnUi(Action action)=>Dispatcher.BeginInvoke(()=>{if(!quitting)action();});
        recorder.Changed+=()=>OnUi(()=>{if(IsVisible||home?.IsVisible==true)UpdateStates();});
        recorder.Problem+=message=>OnUi(()=>NotificationRequested?.Invoke(message));
        recorder.Stopped+=()=>OnUi(RestoreReplay);
        recorder.Saved+=path=>{
            engine.RequestPreview(path);
            OnUi(()=>{SavedClipNotification?.Invoke(path);NotificationRequested?.Invoke("Recording saved: "+System.IO.Path.GetFileName(path));});
        };
        recordClock.Tick+=(_,_)=>{
            bool watching=home?.IsVisible==true&&homeTab=="Record"||IsVisible&&tab=="Record";
            if(!recorder.Active||!watching){recordClock.Stop();return;}
            foreach(string page in new[]{"home-record","overlay-record"})if(stateUpdates.TryGetValue(page,out var update))update();
        };
    }

    internal async Task ToggleRecordingAsync()
    {
        if(recordBusy||quitting)return;
        if(recorder.Active)
        {
            recordBusy=true;UpdateStates();
            try{await recorder.StopAsync();}
            finally{recordBusy=false;UpdateStates();}
            return;
        }
        if(changing){NotificationRequested?.Invoke("Instant replay is still starting or stopping. Try again in a moment.");return;}
        // Replay stops first, so only one recorder ever uses the display and the video encoder.
        recordBusy=changing=true;
        resumeReplay=armed;armed=false;notifyAutoResume=false;autoResumeTimer.Stop();
        UpdateStates();
        try
        {
            if(pendingReplaySave is {} save)await save.Task;
            await engine.FinishPendingSaveAsync();
            await engine.StopAsync();
            var display=preferences.RecordDisplay is null?null:DxgiDisplays.Choose(DxgiDisplays.Options(),preferences.RecordDisplay);
            await recorder.StartAsync(new CaptureSettings(preferences.RecordProfile??preferences.Profile,0,preferences.Desktop,preferences.Mic,preferences.InputId,
                display?.DeviceName,preferences.CaptureBackend,"h264",preferences.AudioSources.ToArray(),preferences.RecordFrameRate));
        }
        catch(Exception e)
        {
            Log("Recording: "+e);
            NotificationRequested?.Invoke("Could not start recording: "+e.Message);
        }
        finally
        {
            changing=recordBusy=false;
            if(recorder.Active)UpdateStates();else RestoreReplay();
        }
    }

    // Runs after every recording, including one that ended by itself.
    private async void RestoreReplay()
    {
        if(recorder.Active||changing)return;
        if(resumeReplay){resumeReplay=false;armed=true;engine.RetryNow();}
        UpdateAutoResumeTimer();UpdateStates();
        await EnsureReplayAsync();
    }

    private UIElement RecordView(bool dashboard)
    {
        var state=Text("",11);state.FontWeight=FontWeights.Bold;
        var time=Text("0:00:00",dashboard?46:38);time.FontWeight=FontWeights.SemiBold;time.Margin=new Thickness(0,2,0,0);
        System.Windows.Documents.Typography.SetNumeralAlignment(time,FontNumeralAlignment.Tabular);
        var detail=Text("",11);detail.Foreground=Muted;
        var toggle=Button("",()=>_=ToggleRecordingAsync());toggle.Height=46;toggle.Margin=new Thickness(0,12,0,8);
        var note=Text("",11);note.Foreground=Muted;
        void Refresh()
        {
            bool active=recorder.Active;
            state.Text=active?"● RECORDING":recorder.Saving?recorder.SaveStage:"READY TO RECORD";
            state.Foreground=active?ThemePalette.AccentText:Muted;
            time.Text=active?recorder.Elapsed.ToString(@"h\:mm\:ss"):"0:00:00";
            time.Foreground=active?ThemePalette.Foreground:Muted;
            var profile=QualityProfiles.Get(preferences.RecordProfile);
            detail.Text=active?$"{profile.Name} · {preferences.RecordFrameRate} FPS · {recorder.Bytes/1048576d:N0} MB so far"
                :$"{profile.Name} · {preferences.RecordFrameRate} FPS · about {(profile.Bitrate+400_000L)*3600/8/1e9:0.#} GB per hour at most";
            note.Text=active?"Instant replay is off until you stop.":"Instant replay stops while you record and comes back afterwards.";
            // Rebuilt only when it flips, because this runs twice a second.
            string text=active?"Stop recording":"Start recording",tag=text+preferences.RecordShortcut;
            if(!Equals(toggle.Tag,tag))
            {
                toggle.Tag=tag;
                toggle.Content=Glyph.Labelled(active?Glyph.Stop:Glyph.Dot,text+"   "+preferences.RecordShortcut,true);
                System.Windows.Automation.AutomationProperties.SetName(toggle,text);
                toggle.Background=toggle.BorderBrush=active?ThemePalette.Secondary:ThemePalette.Accent;
                toggle.Foreground=active?ThemePalette.Foreground:ThemePalette.OnAccent;
            }
            toggle.IsEnabled=!recordBusy&&!quitting;
            if(active&&!recordClock.IsEnabled)recordClock.Start();
        }
        stateUpdates[dashboard?"home-record":"overlay-record"]=Refresh;
        Refresh();
        var status=new StackPanel();
        foreach(var item in new UIElement[]{state,time,detail,toggle,note})status.Children.Add(item);

        var options=new StackPanel();
        qualityControls.RemoveAll(w=>!w.TryGetTarget(out _));
        var quality=new QualityControls(preferences,()=>CanChangeRecordSettings,()=>{SavePreferences();UpdateStates();return Task.CompletedTask;},true);
        qualityControls.Add(new(quality));
        options.Children.Add(quality);
        options.Children.Add(CaptureDisplayPicker(dashboard,true));
        var audio=new StackPanel();
        audio.Children.Add(Glyph.WithHelp(Text("AUDIO SOURCES",11),"Shared with instant replay. Choose the microphone and extra lanes on the Capture page and in Settings."));
        audio.Children.Add(AudioToggle("Desktop audio",true,dashboard,"record-"));
        audio.Children.Add(AudioToggle("Microphone",false,dashboard,"record-"));

        if(!dashboard)
        {
            var column=new StackPanel{Margin=new Thickness(4,4,4,8)};
            column.Children.Add(Framed(status));column.Children.Add(Framed(options));column.Children.Add(Framed(audio));
            return column;
        }
        var root=new Grid();
        root.ColumnDefinitions.Add(new(){Width=new GridLength(380)});root.ColumnDefinitions.Add(new());
        var controls=new StackPanel{Margin=new Thickness(0,0,24,8)};
        controls.Children.Add(Framed(status));controls.Children.Add(Framed(options));controls.Children.Add(Framed(audio));
        root.Children.Add(controls);
        var gallery=new Grid{Margin=new Thickness(0,12,0,0)};
        gallery.RowDefinitions.Add(new(){Height=GridLength.Auto});gallery.RowDefinitions.Add(new());
        var header=new DockPanel();
        var folder=Button("Open folder",()=>{
            string path=ScreenRecorder.FolderIn(ReplayEngine.SaveFolder);
            System.IO.Directory.CreateDirectory(path);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path){UseShellExecute=true});
        });
        DockPanel.SetDock(folder,Dock.Right);header.Children.Add(folder);
        var heading=Text("Recordings",16);heading.VerticalAlignment=VerticalAlignment.Center;header.Children.Add(heading);
        gallery.Children.Add(header);
        var list=ClipsView(true,recordings:true);Grid.SetRow(list,1);gallery.Children.Add(list);
        Grid.SetColumn(gallery,1);root.Children.Add(gallery);
        return root;
    }
}
