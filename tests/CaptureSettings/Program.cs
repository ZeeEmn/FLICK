using System.Reflection;
using System.IO;
using System.Runtime.Loader;
using System.Windows;
using System.Windows.Controls;

sealed class Release(string tag):System.Net.Http.HttpMessageHandler
{
    protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage request,CancellationToken cancellation)=>
        Task.FromResult(new System.Net.Http.HttpResponseMessage{Content=new System.Net.Http.StringContent("{\"tag_name\":\""+tag+"\"}")});
}

static class Program
{
    const BindingFlags I=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    static void Check(bool value,string message){if(!value)throw new Exception(message);Console.WriteLine("PASS: "+message);}
    [STAThread] static int Main(string[] args)
    {
        try {
            string folder=Path.GetFullPath(args[0]);
            string assets=Path.Combine(AppContext.BaseDirectory,"Assets");Directory.CreateDirectory(assets);
            foreach(string name in new[]{"flick.ico","flick.png"})File.Copy(Path.Combine(folder,"Assets",name),Path.Combine(assets,name),true);
            AssemblyLoadContext.Default.Resolving+=(_,name)=>File.Exists(Path.Combine(folder,name.Name+".dll"))?AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(folder,name.Name+".dll")):null;
            var assembly=AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(folder,"FLICK.dll"));
            Type Type(string name)=>assembly.GetType("Flick."+name,true)!;
            var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
            var healthType=Type("CaptureHealth");var sampleType=Type("CaptureSample");
            object Sample(long beat,long copies,long lastCopy=1000,long reconnecting=0,bool busy=false)=>Activator.CreateInstance(sampleType,beat,copies,lastCopy,reconnecting,busy)!;
            string? Watch(int seconds,Func<int,object?> sample,Func<int,long> bytes,Func<int,double>? time=null)
            {
                var health=Activator.CreateInstance(healthType,true)!;
                for(int i=0;i<seconds;i++)healthType.GetMethod("Observe",I)!.Invoke(health,[sample(i),bytes(i),time?.Invoke(i)??i]);
                return (string?)healthType.GetProperty("Problem",I)!.GetValue(health);
            }
            Check(Watch(600,i=>Sample(i,i*60),i=>i*1000L) is null,"Normal recording is healthy");
            Check(Watch(36000,i=>Sample(i,5),_=>1000) is null,"A still screen for ten hours is healthy");
            Check(Watch(600,i=>Sample(i,5,1000,1),_=>1000) is null,"Waiting for a locked display is healthy");
            Check(Watch(600,i=>Sample(i,i/60),i=>i/60) is null,"A clock ticking once a minute is healthy");
            Check(Watch(120,i=>Sample(i,i*3L),_=>1000) is null,"A nearly still screen that has not finished a fragment is healthy");
            Check(Watch(30,_=>Sample(7,7),_=>1000) is not null,"A frozen capture loop is detected");
            Check(Watch(30,i=>Sample(i,50,1000,0,true),_=>1000) is not null,"A stuck encoder is detected");
            Check(Watch(30,i=>Sample(i,i*60),_=>1000) is not null,"Frames with no video output are detected");
            Check(Watch(60,_=>null,_=>0) is not null,"A recorder that never starts is detected");
            Check(Watch(600,i=>Sample(i,i<300?i:i+1,i<300?i*1000L:i*1000L+11*60_000),i=>i*1000L) is not null,"Frames returning after a long idle gap start a new recorder");
            Check(Watch(600,i=>Sample(i,i/300,i/300*300_000L+1),i=>i/300) is null,"A screen changing every five minutes is healthy");
            Check(Watch(30,i=>Sample(i,i*60),i=>i*1000L,_=>50) is not null,"Video whose clock has stopped is detected");
            {
                // The same fragment again and again stands for a stream whose timestamps have stopped.
                string raw=Path.Combine(Path.GetTempPath(),"flick-test-"+Guid.NewGuid().ToString("N")+".mp4");
                var start=new System.Diagnostics.ProcessStartInfo(Path.Combine(folder,"tools","ffmpeg.exe")){UseShellExecute=false,CreateNoWindow=true};
                foreach(string part in new[]{"-v","error","-f","lavfi","-i","testsrc2=size=320x240:rate=30:duration=2","-pix_fmt","yuv420p","-c:v","libx264","-g","60","-movflags","+frag_keyframe+empty_moov+default_base_moof","-f","mp4",raw})start.ArgumentList.Add(part);
                using(var tool=System.Diagnostics.Process.Start(start)!){tool.WaitForExit(20000);Check(tool.ExitCode==0,"Test video created");}
                byte[] video=File.ReadAllBytes(raw);File.Delete(raw);
                int Find(string type){for(int at=0;at<video.Length;at+=(int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(video.AsSpan(at)))if(System.Text.Encoding.ASCII.GetString(video,at+4,4)==type)return at;throw new Exception("No "+type);}
                int moof=Find("moof"),mdat=Find("mdat"),end=mdat+(int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(video.AsSpan(mdat));
                var bufferType=Type("Mp4ReplayBuffer");using var ring=(Stream)Activator.CreateInstance(bufferType,true)!;
                long clock=0;bufferType.GetProperty("Clock",I)!.SetValue(ring,(Func<long>)(()=>clock));bufferType.GetProperty("HistorySeconds")!.SetValue(ring,60);
                ring.Write(video,0,moof);
                for(int i=0;i<5000;i++){clock+=2000;ring.Write(video,moof,end-moof);}
                long bytes=(((double Seconds,long Bytes))bufferType.GetProperty("Statistics")!.GetValue(ring)!).Bytes;
                Check(bytes>0&&bytes<=(end-moof)*45L,"Memory stays bounded when timestamps stop ("+bytes/(end-moof)+" of 5000 fragments kept)");
            }
            string? Stale(object? sample,bool suspect,long now,int seconds)=>(string?)healthType.GetMethod("StaleReason",BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(null,[sample,suspect,now,seconds]);
            Check(Stale(Sample(1,1,100_000),false,101_000,120) is null,"Recent footage can be saved");
            Check(Stale(Sample(1,1,100_000),true,101_000,120) is not null,"A frozen recorder cannot save");
            Check(Stale(Sample(1,1,100_000),false,100_000+2*3_600_000,120) is not null,"Two-hour-old footage cannot be saved as a new clip");
            Check(Stale(Sample(1,1,100_000,100_000),false,130_000,120) is not null,"Old footage cannot be saved while reconnecting");
            double Delay(int failures)=>((TimeSpan)healthType.GetMethod("RestartDelay",BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(null,[failures])!).TotalSeconds;
            Check(Delay(0)==2&&Delay(2)>Delay(1)&&Delay(100)==15,"Restart waits grow and stay bounded");
            var preferences=Activator.CreateInstance(Type("ProductSettings"),true)!;
            bool editable=false;int applications=0;
            Func<Task> apply=()=>{applications++;return Task.CompletedTask;};
            StackPanel Create()=>(StackPanel)Activator.CreateInstance(Type("QualityControls"),I,null,new object[]{preferences,(Func<bool>)(()=>editable),apply,false},null)!;
            var home=Create();var sidebar=Create();
            object Field(object obj,string name)=>obj.GetType().GetField(name,I)!.GetValue(obj)!;
            void Refresh(object obj)=>obj.GetType().GetMethod("Refresh",I)!.Invoke(obj,null);
            var profile=Type("ProductSettings").GetProperty("Profile")!;
            var rate=Type("ProductSettings").GetProperty("FrameRate")!;
            profile.SetValue(preferences,"Default");
            Type("ProductSettings").GetMethod("Normalize",I)!.Invoke(preferences,null);
            Check((string)profile.GetValue(preferences)! =="Balanced","Saved Default profile migrates to Balanced");
            Refresh(home);Refresh(sidebar);
            foreach(var view in new[]{home,sidebar}) {
                var selector=(ComboBox)Field(view,"selector");
                var buttons=(Dictionary<int,Button>)Field(view,"fpsChoices");
                Check(!selector.IsEnabled&&buttons.Values.All(b=>!b.IsEnabled),"Profile and FPS disabled while replay is armed");
                selector.SelectedValue="High";buttons[30].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check((string)profile.GetValue(preferences)! =="Balanced"&&(int)rate.GetValue(preferences)! ==60&&applications==0,"Delayed profile/FPS events cannot mutate active settings");
            }
            editable=true;Refresh(home);Refresh(sidebar);
            ((ComboBox)Field(home,"selector")).SelectedValue="High";
            ((Dictionary<int,Button>)Field(sidebar,"fpsChoices"))[30].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Refresh(home);Refresh(sidebar);
            Check((string)profile.GetValue(preferences)! =="High"&&(int)rate.GetValue(preferences)! ==30&&applications==2,"Paused profile and FPS edits apply to the shared settings model");
            Check(((ComboBox)Field(sidebar,"selector")).SelectedValue?.ToString()=="High","Home and sidebar agree after refresh");
            editable=false;Refresh(home);Refresh(sidebar);
            Check(!((ComboBox)Field(home,"selector")).IsEnabled&&!((ComboBox)Field(sidebar,"selector")).IsEnabled,"Both views relock when replay resumes");
            using var engine=(IDisposable)Activator.CreateInstance(Type("ReplayEngine"),true)!;
            var shell=(Window)Activator.CreateInstance(Type("Shell"),engine,(Action)(()=>{}),true)!;
            void Set(string name,bool value)=>Type("Shell").GetField(name,I)!.SetValue(shell,value);
            bool Allowed()=>(bool)Type("Shell").GetProperty("CanChangeCaptureSettings",I)!.GetValue(shell)!;
            try {
                Check(!Allowed(),"Startup remains locked before engine becomes active");
                var settingsView=(Grid)Type("Shell").GetMethod("SettingsView",I)!.Invoke(shell,[true])!;
                static IEnumerable<DependencyObject> Tree(DependencyObject node)=>LogicalTreeHelper.GetChildren(node)
                    .OfType<DependencyObject>().SelectMany(child=>Tree(child).Prepend(child));
                // Each section is attached only while selected, so open them in turn.
                var backend=Tree(settingsView.Children[0]).OfType<Button>().ToArray().SelectMany(section=>{
                    section.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    return Tree(settingsView.Children[1]).OfType<ComboBox>().ToArray();
                }).Single(box=>box.Items.Contains("Windows Graphics Capture (Beta)"));
                Check(!backend.IsEnabled&&backend.SelectedIndex==0,"DXGI is the default and the backend is locked while replay is armed");
                backend.SelectedIndex=1;
                Check(backend.SelectedIndex==0,"A delayed selection cannot switch capture backends while armed");
                Set("armed",false);Check(Allowed(),"Fully paused capture settings unlock");
                Type("Shell").GetMethod("UpdateStates",I)!.Invoke(shell,null);
                Check(backend.IsEnabled,"Backend selection is enabled after pausing");
                backend.SelectedIndex=1;
                var shellPreferences=Type("Shell").GetProperty("Preferences",I)!.GetValue(shell)!;
                var autoResume=Type("ProductSettings").GetProperty("AutoResumeReplay")!;
                var timer=(System.Windows.Threading.DispatcherTimer)Field(shell,"autoResumeTimer");
                var updateTimer=Type("Shell").GetMethod("UpdateAutoResumeTimer",I)!;
                updateTimer.Invoke(shell,null);
                Check(!(bool)autoResume.GetValue(shellPreferences)!&&!timer.IsEnabled,"Auto-resume defaults to off");
                autoResume.SetValue(shellPreferences,true);
                updateTimer.Invoke(shell,null);
                Check(timer.IsEnabled&&timer.Interval==TimeSpan.FromMinutes(2),"Opting in while paused schedules a two-minute resume");
                autoResume.SetValue(shellPreferences,false);
                updateTimer.Invoke(shell,null);
                Check(!timer.IsEnabled,"Turning auto-resume off cancels the pending resume");
                string Offered(string tag)
                {
                    using var client=new System.Net.Http.HttpClient(new Release(tag));
                    var check=(Task)Type("UpdateChecker").GetMethod("CheckCoreAsync",BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(null,[client,new Version(assembly.GetName().Version!.ToString(3)),CancellationToken.None])!;
                    check.GetAwaiter().GetResult();
                    var result=check.GetType().GetProperty("Result")!.GetValue(check)!;
                    return result.GetType().GetProperty("State",I)!.GetValue(result)!.ToString()!;
                }
                var number=assembly.GetName().Version!;
                bool preview=((string)Type("UpdateChecker").GetProperty("DisplayVersion",BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null)!).Contains('-');
                Check(Offered("v"+number.ToString(3))==(preview?"Available":"Current"),"The final release is offered to a preview only");
                Check(Offered("v1.0.0")=="Current","An older release is never offered");
                var audioType=Type("AudioReplay");
                using(var missing=(IDisposable)Activator.CreateInstance(audioType,I,null,[System.Diagnostics.Stopwatch.StartNew(),30],null)!)
                {
                    var source=Activator.CreateInstance(Type("AudioSourceSetting"),["{0.0.1.00000000}.{11111111-2222-3333-4444-555555555555}","Missing",true,null])!;
                    var sources=Array.CreateInstance(source.GetType(),1);sources.SetValue(source,0);
                    audioType.GetMethod("Configure",I)!.Invoke(missing,[false,false,null,sources]);
                    var meter=((Array)audioType.GetMethod("Meters",I)!.Invoke(missing,null)!).Cast<object>().Single(m=>(string)m.GetType().GetProperty("Title")!.GetValue(m)! == "Missing");
                    Check((bool)meter.GetType().GetProperty("Enabled")!.GetValue(meter)!&&!(bool)meter.GetType().GetProperty("Available")!.GetValue(meter)!,"A missing audio source waits for its device");
                }
                string notes;
                using(var resource=assembly.GetManifestResourceStream("Flick.PatchNotes.txt")!)
                using(var reader=new StreamReader(resource))notes=reader.ReadToEnd();
                var noteContent=(StackPanel)Type("PatchNotes").GetMethod("FormatNotes",BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(null,[notes])!;
                var panels=noteContent.Children.OfType<Border>().ToArray();
                var headings=notes.ReplaceLineEndings("\n").Split('\n');
                int Entries(bool featuredOnly)
                {
                    int count=0;bool isNew=false;
                    foreach(string line in headings)
                        if(line.StartsWith("## "))isNew=line=="## New:";
                        else if(line.StartsWith("### ")&&isNew==featuredOnly)count++;
                    return count;
                }
                var built=assembly.GetName().Version!;
                Check(notes.StartsWith("# Patch Notes V"+built.ToString(3)+":")||built.Build==0&&notes.StartsWith("# Patch Notes V"+built.ToString(2)+":"),"Patch notes describe the build version");
                Check(panels.Length>0&&panels.Length==headings.Count(line=>line.StartsWith("## ")),"Patch notes use one panel per category");
                Expander[] DevNotes(bool featuredOnly)=>panels.Where(panel=>(panel.BorderThickness.Left==3)==featuredOnly)
                    .SelectMany(panel=>((StackPanel)panel.Child).Children.OfType<Expander>()).ToArray();
                Check(DevNotes(true).Length==Entries(true)&&DevNotes(true).All(note=>note.IsExpanded),"New entries open their developer notes");
                Check(DevNotes(false).Length==Entries(false)&&DevNotes(false).All(note=>!note.IsExpanded),
                    "QOL and bug fix developer notes start collapsed");
                var version=(TextBlock)Type("Shell").GetMethod("VersionLabel",BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(null,null)!;
                string build="FLICK v"+assembly.GetName().Version!.ToString(3);
                Check((version.Text==build||version.Text.StartsWith(build+"-dev.")||version.Text.StartsWith(build+"-preview."))&&
                    !version.Text.Contains('+'),"Home footer uses the build version without commit metadata");
                Check((string)Type("ProductSettings").GetProperty("CaptureBackend")!.GetValue(shellPreferences)! == "Windows Graphics Capture (Beta)"&&Allowed(),
                    "Selecting WGC Beta while paused records the preference without starting replay");
                var duration=Type("ProductSettings").GetProperty("Seconds")!;
                duration.SetValue(shellPreferences,300);
                profile.SetValue(shellPreferences,"Very High");
                ((Task)Type("Shell").GetMethod("ApplyQualityAsync",I)!.Invoke(shell,null)!).GetAwaiter().GetResult();
                Check((int)duration.GetValue(shellPreferences)! == 300,"Changing profile preserves the selected replay length");
                Set("changing",true);Check(!Allowed(),"Stopping/starting transition remains locked");Set("changing",false);
                Type("ReplayEngine").GetProperty("Active",I)!.SetValue(engine,true);Check(!Allowed(),"Active engine cannot be edited even if pause was requested");
                Type("ReplayEngine").GetProperty("Active",I)!.SetValue(engine,false);
                Set("armed",true);Check(!Allowed(),"Automatic recovery remains locked");Set("armed",false);
                Type("Shell").GetMethod("ApplyQualityAsync",I)!.Invoke(shell,null);
                Check(!((Task)Type("Shell").GetMethod("ApplyQualityAsync",I)!.Invoke(shell,null)!).IsFaulted&&Allowed(),"Applying paused quality settings keeps replay paused");
            } finally {Type("Shell").GetMethod("Release",I)!.Invoke(shell,null);shell.Close();}
            Console.WriteLine("ALL CAPTURE SETTINGS REGRESSIONS PASSED");return 0;
        } catch(Exception e){Console.Error.WriteLine(e);return 1;}
    }
}
