using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using NAudio.Wave;

namespace Flick;

// Ordinary screen recording. Everything goes straight to disk, so length is limited by free space, not memory.
// Instant replay is stopped by the shell while this runs. An interrupted recording is finished on the next start.
internal sealed class ScreenRecorder : IDisposable
{
    internal const string FolderName="Recordings";
    private const string WorkPrefix=".recording-",VideoFile="video.fmp4",LanesFile="lanes.json";
    private const long SpareBytes=512L*1024*1024;
    private const int QuickFailureLimit=5;
    private readonly object gate=new();
    private readonly List<Task> saves=new();
    private readonly Stopwatch elapsed=new();
    private CancellationTokenSource? stop;
    private Task run=Task.CompletedTask;
    private Part? current;
    private int saving;
    private bool wantDesktop,wantMic;

    internal bool Active {get;private set;}
    internal TimeSpan Elapsed=>elapsed.Elapsed;
    internal long Bytes=>current?.Bytes??0;
    internal bool Saving=>Volatile.Read(ref saving)>0;
    internal string SaveStage {get;private set;}="";
    internal string? ActiveDisplayName=>current?.Display;
    internal bool MicrophoneLive=>current?.Audio.MicrophoneLive==true;
    internal event Action? Changed;
    internal event Action? Stopped;
    internal event Action<string>? Saved;
    internal event Action<string>? Problem;
    internal static string FolderIn(string root)=>Path.Combine(root,FolderName);

    // The one place that turns fragments on disk plus running audio into a part of a recording.
    private sealed class Part(string folder,Process worker,DiskTee video,AudioReplay audio,CaptureHealthReader reader,Stopwatch clock,string display,bool wgc)
    {
        internal string Folder=>folder;
        internal Process Worker=>worker;
        internal DiskTee Video=>video;
        internal AudioReplay Audio=>audio;
        internal CaptureHealthReader Reader=>reader;
        internal Stopwatch Clock=>clock;
        internal string Display=>display;
        internal bool Wgc=>wgc;
        // By lane position, which stays the same for the whole recording.
        internal readonly SortedDictionary<int,LaneFile> Lanes=new();
        internal Task Pump=Task.CompletedTask,Errors=Task.CompletedTask;
        internal double Epoch=-1;
        internal long Bytes=>video.Length+Lanes.Values.Sum(lane=>lane.Length);
        // When video time zero happened on the audio clock. Known once the first fragment arrives.
        internal bool FindEpoch()
        {
            if(Volatile.Read(ref Epoch)>=0)return true;
            if(video.FirstFragment is not {} first)return false;
            Volatile.Write(ref Epoch,Math.Max(0,first));
            return true;
        }
    }

    // Writes every byte to disk and lets the replay parser read the timing the watchdog needs.
    private sealed class DiskTee(string path,Stopwatch clock) : Stream
    {
        private readonly FileStream file=new(path,FileMode.CreateNew,FileAccess.Write,FileShare.Read,1<<20);
        private readonly Mp4ReplayBuffer timing=new(){HistorySeconds=1};
        private double first=-1;
        internal double? FirstFragment=>Volatile.Read(ref first) is >=0 and var value?value:null;
        internal double LatestTime=>timing.LatestTime;
        public override bool CanRead=>false;
        public override bool CanSeek=>false;
        public override bool CanWrite=>true;
        public override long Length=>timing.Length;
        public override long Position{get=>Length;set=>throw new NotSupportedException();}
        public override void Write(byte[] buffer,int offset,int count)
        {
            file.Write(buffer,offset,count);
            timing.Write(buffer,offset,count);
            if(first<0&&timing.LatestTime>0)Volatile.Write(ref first,Math.Max(0,clock.Elapsed.TotalSeconds-timing.LatestTime));
        }
        public override void Flush()=>file.Flush();
        public override int Read(byte[] buffer,int offset,int count)=>throw new NotSupportedException();
        public override long Seek(long offset,SeekOrigin origin)=>throw new NotSupportedException();
        public override void SetLength(long value)=>throw new NotSupportedException();
        protected override void Dispose(bool disposing){if(disposing){file.Dispose();timing.Dispose();}base.Dispose(disposing);}
    }

    // A WAV file that starts at video time zero. Gaps become silence. The header is valid from the
    // first byte, so a file cut short by a crash still opens.
    internal sealed class LaneFile : IDisposable
    {
        private static readonly byte[] Silence=new byte[1<<16];
        private readonly FileStream file;
        private readonly WaveFormat format;
        private readonly long dataStart;
        private long position;
        internal string Path=>file.Name;
        internal string Title {get;}
        internal long Length=>Volatile.Read(ref position);
        internal LaneFile(string path,string title,WaveFormat format)
        {
            this.format=format;Title=title;
            file=new(path,FileMode.CreateNew,FileAccess.Write,FileShare.Read,1<<16);
            using var writer=new BinaryWriter(file,Encoding.ASCII,true);
            writer.Write("RIFF"u8);writer.Write(uint.MaxValue);writer.Write("WAVEfmt "u8);
            format.Serialize(writer);
            writer.Write("data"u8);writer.Write(uint.MaxValue);
            writer.Flush();dataStart=file.Position;
        }
        internal void Append(double start,ReadOnlySpan<byte> sound)
        {
            long offset=Align(start),skip=Math.Max(0,position-offset);
            if(skip>=sound.Length)return;
            Pad(offset);
            file.Write(sound[(int)skip..]);
            Volatile.Write(ref position,position+sound.Length-skip);
        }
        internal void Finish(double seconds)
        {
            long total=Align(seconds);
            Pad(total);
            file.Flush();
            if(position>total){file.SetLength(dataStart+total);position=total;}
            if(dataStart+position<uint.MaxValue)
            {
                using var writer=new BinaryWriter(file,Encoding.ASCII,true);
                file.Position=4;writer.Write((uint)(dataStart+position-8));
                file.Position=dataStart-4;writer.Write((uint)position);
            }
        }
        private long Align(double seconds)=>(long)(seconds*format.AverageBytesPerSecond)/format.BlockAlign*format.BlockAlign;
        private void Pad(long until)
        {
            while(position<until)
            {
                int count=(int)Math.Min(Silence.Length,until-position);
                file.Write(Silence,0,count);Volatile.Write(ref position,position+count);
            }
        }
        public void Dispose()=>file.Dispose();
    }

    internal async Task StartAsync(CaptureSettings settings)
    {
        if(Active)throw new InvalidOperationException("A recording is already running.");
        wantDesktop=settings.Desktop;wantMic=settings.Mic;
        var part=await Task.Run(()=>OpenAsync(settings));
        stop=new CancellationTokenSource();current=part;elapsed.Restart();Active=true;
        var token=stop.Token;
        run=Task.Run(()=>RunAsync(part,settings,token));
        Changed?.Invoke();
    }

    // Returns when capture has ended. Saving carries on in the background.
    internal async Task StopAsync(){stop?.Cancel();await run;}
    internal Task FinishSavesAsync(){lock(gate)return Task.WhenAll(saves.ToArray());}

    internal void SetAudio(bool desktop,bool mic,string? inputId)
    {
        wantDesktop=desktop;wantMic=mic;
        current?.Audio.SetEnabled(desktop,mic,inputId);
    }

    private async Task RunAsync(Part first,CaptureSettings settings,CancellationToken token)
    {
        Part? part=first;
        int failures=0;
        try
        {
            while(part is not null)
            {
                var (problem,fatal)=await WatchAsync(part,token);
                double end=part.Clock.Elapsed.TotalSeconds;
                await CloseAsync(part);
                QueueSave(part,end);
                if(problem is not null)PrivateLog.Write("recording.log","Capture ended: "+problem);
                failures=end<10?failures+1:0;
                if(fatal||failures>=QuickFailureLimit)
                {
                    Problem?.Invoke("Recording stopped: "+problem+". What was recorded is being saved.");
                    break;
                }
                if(token.IsCancellationRequested)break;
                // The display changed or the recorder failed. Keep going in a second file.
                part=null;current=null;
                for(int attempt=0;part is null&&!token.IsCancellationRequested;attempt++)
                {
                    try{await Task.Delay(CaptureHealth.RestartDelay(attempt),token);}catch(OperationCanceledException){break;}
                    try{current=part=await OpenAsync(settings with{Desktop=wantDesktop,Mic=wantMic});}
                    catch(Exception e){if(attempt==0)PrivateLog.Write("recording.log","Waiting to continue: "+e.Message);}
                }
            }
        }
        catch(Exception e){PrivateLog.Write("recording.log",e.ToString());Problem?.Invoke("Recording stopped: "+e.Message);}
        finally{current=null;elapsed.Stop();Active=false;Changed?.Invoke();Stopped?.Invoke();}
    }

    private static async Task<Part> OpenAsync(CaptureSettings settings)
    {
        if(settings.CaptureApi==WgcCapture.Beta)
        {
            Part? beta=null;
            try
            {
                beta=Open(settings);
                for(var wait=Stopwatch.StartNew();wait.Elapsed<TimeSpan.FromSeconds(8)&&!beta.Worker.HasExited;await Task.Delay(100))
                    if(beta.FindEpoch())return beta;
                throw new IOException("Windows Graphics Capture did not produce video.");
            }
            catch(Exception e) when(e is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                PrivateLog.Write("recording.log",e.Message+" Using DXGI.");
                if(beta is not null){await CloseAsync(beta);DeleteWork(beta.Folder);}
            }
        }
        return Open(settings with{CaptureApi=WgcCapture.Dxgi});
    }

    private static Part Open(CaptureSettings settings)
    {
        ReplayEngine.RequireVideoTools();
        bool wgc=settings.CaptureApi==WgcCapture.Beta;
        var display=DxgiDisplays.Resolve(settings.DisplayId);
        var plan=QualityProfiles.Plan(settings.Profile,settings.FrameRate,display.Width,display.Height);
        var encoder=EncoderCatalog.Detect(settings.Codec,display);
        string workerPath=ReplayEngine.Tool(wgc?WgcCapture.Worker:QualityProfiles.Worker(plan));
        if(wgc)SecurityBootstrap.Verify(Path.Combine(AppContext.BaseDirectory,"tools",WgcCapture.Bridge));
        string root=FolderIn(ReplayEngine.SaveFolder);Directory.CreateDirectory(root);
        if(FreeSpace(root)<SpareBytes*2)throw new IOException("There is less than 1 GB free on the recordings drive. Free some space first.");
        string folder=Path.Combine(root,WorkPrefix+DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss",CultureInfo.InvariantCulture));
        while(Directory.Exists(folder))folder+="x";
        File.SetAttributes(Directory.CreateDirectory(folder).FullName,FileAttributes.Directory|FileAttributes.Hidden);
        var clock=Stopwatch.StartNew();
        var audio=new AudioReplay(clock,300);
        DiskTee? video=null;Process? worker=null;
        try
        {
            try{audio.Configure(settings.Desktop,settings.Mic,settings.InputId,settings.AudioSources??[]);}
            catch(Exception e){PrivateLog.Write("recording.log","Audio unavailable: "+e.Message);}
            video=new DiskTee(Path.Combine(folder,VideoFile),clock);
            var launch=new ProcessStartInfo(workerPath){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
            launch.Environment[DesktopCapture.DisplayEnvironment]=display.DeviceName;
            string[] capture=wgc?WgcCapture.Arguments(plan,encoder):DesktopCapture.Arguments(width:plan.SourceWidth,height:plan.SourceHeight,
                spinUs:0,postFilter:QualityProfiles.Filter(plan,encoder),fps:plan.Fps,adapterIndex:display.AdapterIndex);
            foreach(string argument in capture.Concat(QualityProfiles.EncoderArguments(plan,encoder)))launch.ArgumentList.Add(argument);
            worker=Process.Start(launch)??throw new IOException("Could not start the screen recorder.");
            var part=new Part(folder,worker,video,audio,new CaptureHealthReader(worker.Id),clock,display.DeviceName,wgc);
            part.Pump=worker.StandardOutput.BaseStream.CopyToAsync(video);
            part.Errors=Task.Run(async()=>{while(await part.Worker.StandardError.ReadLineAsync() is {} line)PrivateLog.Write("recording.log",line);});
            PrivateLog.Write("recording.log",$"Started {plan.Width}x{plan.Height} {plan.Fps} FPS {encoder.Name} {settings.CaptureApi}");
            return part;
        }
        catch
        {
            if(worker is {HasExited:false})worker.Kill(true);
            audio.Dispose();video?.Dispose();DeleteWork(folder);
            throw;
        }
    }

    // One pass a second: store audio, look at the recorder's health and at the free space.
    private static async Task<(string? Problem,bool Fatal)> WatchAsync(Part part,CancellationToken token)
    {
        var health=new CaptureHealth();
        using var timer=new PeriodicTimer(TimeSpan.FromSeconds(1));
        for(int second=1;;second++)
        {
            try{await timer.WaitForNextTickAsync(token);}catch(OperationCanceledException){return (null,false);}
            if(part.Pump.IsFaulted||part.Pump.IsCompleted&&!part.Worker.HasExited)
                return (part.Pump.Exception?.InnerException?.Message??"the video stream ended",part.Pump.Exception?.InnerException is IOException);
            if(part.Worker.HasExited)return ("the recorder closed",false);
            try{StoreAudio(part);}catch(IOException e){return (e.Message,true);}
            health.Observe(part.Reader.Read(),part.Video.Length,part.Video.LatestTime);
            if(health.Problem is {} problem)return (problem,false);
            // Saving needs room for a second copy of the video.
            if(second%5==0&&FreeSpace(part.Folder)<part.Bytes+SpareBytes)return ("the drive is almost full",true);
        }
    }

    private static void StoreAudio(Part part)
    {
        if(!part.FindEpoch())return;
        int index=0;bool added=false;
        foreach(var (title,format,packets) in part.Audio.Drain())
        {
            if(packets is not null)
            {
                if(!part.Lanes.TryGetValue(index,out var lane)){part.Lanes[index]=lane=new LaneFile(LanePath(part.Folder,index),title,format);added=true;}
                foreach(var (start,sound) in packets)lane.Append(start-part.Epoch,sound);
            }
            index++;
        }
        if(added)File.WriteAllText(Path.Combine(part.Folder,LanesFile),JsonSerializer.Serialize(part.Lanes.ToDictionary(lane=>lane.Key,lane=>lane.Value.Title)));
    }
    private static string LanePath(string folder,int index)=>Path.Combine(folder,$"audio{index}.wav");

    private static async Task CloseAsync(Part part)
    {
        var worker=part.Worker;
        if(part.Wgc)WgcCapture.StopAcquisition(worker);else DesktopCapture.StopAcquisition(worker);
        using(var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(10)))
        {
            try
            {
                if(!worker.HasExited)
                {
                    try{await worker.StandardInput.WriteLineAsync("q".AsMemory(),deadline.Token);await worker.StandardInput.FlushAsync(deadline.Token);}
                    catch(IOException){/* The worker can close its input as it exits. */}
                    await worker.WaitForExitAsync(deadline.Token);
                }
            }
            catch(OperationCanceledException){PrivateLog.Write("recording.log","The recorder needed a forced stop.");worker.Kill(true);}
        }
        try{await Task.WhenAll(part.Pump,part.Errors).WaitAsync(TimeSpan.FromSeconds(10));}
        catch(Exception e) when(e is IOException or InvalidDataException or NotSupportedException or TimeoutException or ObjectDisposedException){PrivateLog.Write("recording.log","Recorder output: "+e.Message);}
        try{StoreAudio(part);}catch(IOException e){PrivateLog.Write("recording.log","Audio: "+e.Message);}
        part.Audio.Dispose();part.Reader.Dispose();
        try{part.Video.Dispose();}catch(IOException e){PrivateLog.Write("recording.log",e.Message);}
        worker.Dispose();
    }

    private void QueueSave(Part part,double end)
    {
        double seconds=part.Epoch>=0?Math.Max(0,end-part.Epoch):0;
        foreach(var lane in part.Lanes.Values)
        {
            try{lane.Finish(seconds);}
            catch(IOException e){PrivateLog.Write("recording.log","Audio: "+e.Message);}
            try{lane.Dispose();}catch(IOException){}
        }
        TrackSave(part.Folder);
    }

    private void TrackSave(string folder)
    {
        Interlocked.Increment(ref saving);
        var task=Task.Run(async()=>{
            try
            {
                if(await SaveAsync(folder) is {} path)Saved?.Invoke(path);
            }
            catch(Exception e)
            {
                PrivateLog.Write("recording.log","Save failed: "+e);
                Problem?.Invoke("The recording could not be finished: "+e.Message+" Its files are kept, and FLICK will try again the next time it starts.");
            }
            finally{Interlocked.Decrement(ref saving);SaveStage="";Changed?.Invoke();}
        });
        lock(gate){saves.RemoveAll(save=>save.IsCompleted);saves.Add(task);}
    }

    // Finishes recordings that a crash or a power cut interrupted.
    internal void Recover()
    {
        foreach(string root in StorageLocations.Roots().Select(FolderIn).Where(Directory.Exists))
            foreach(string folder in Directory.GetDirectories(root,WorkPrefix+"*"))
            {
                if(string.Equals(folder,current?.Folder,StringComparison.OrdinalIgnoreCase))continue;
                PrivateLog.Write("recording.log","Finishing an interrupted recording.");
                TrackSave(folder);
            }
    }

    private async Task<string?> SaveAsync(string folder)
    {
        string video=Path.Combine(folder,VideoFile),root=Path.GetDirectoryName(folder)!;
        // Shorter than one fragment: nothing was recorded.
        if(!File.Exists(video)||new FileInfo(video).Length<4096){DeleteWork(folder);return null;}
        var timing=Stopwatch.StartNew();
        SaveStage="Saving recording…";Changed?.Invoke();
        long bytes=new FileInfo(video).Length;
        if(FreeSpace(root)<bytes+bytes/20+64*1024*1024)throw new IOException("There is not enough free space.");
        string lanes=Path.Combine(folder,LanesFile);
        var titles=File.Exists(lanes)?JsonSerializer.Deserialize<SortedDictionary<int,string>>(await File.ReadAllTextAsync(lanes))??new():new();
        var tracks=titles.Select(lane=>new AudioReplay.AudioTrackFile(LanePath(folder,lane.Key),lane.Value)).Where(track=>File.Exists(track.Path)).ToArray();
        string output=Path.Combine(folder,"finished.mp4");
        double length=tracks.Length==0?0:tracks.Max(WaveSeconds);
        var args=new List<string>{"-hide_banner","-loglevel","error","-nostdin","-nostats","-progress","pipe:1","-y","-i",video};
        foreach(var track in tracks){args.Add("-i");args.Add(track.Path);}
        args.AddRange(["-map","0:v:0","-c:v","copy"]);
        AudioCompatibility.MapSavedAudio(args,tracks);
        args.AddRange(["-avoid_negative_ts","make_zero"]);
        // Moving the index to the front rewrites the whole file, which is not worth it for a huge one.
        if(bytes<2L*1024*1024*1024)args.AddRange(["-movflags","+faststart"]);
        args.Add(output);
        int shown=-1;
        await ReplayEngine.RunToolAsync("ffmpeg",args,TimeSpan.FromMinutes(15)+TimeSpan.FromSeconds(length),default,line=>{
            const string prefix="out_time_us=";
            if(length<=0||!line.StartsWith(prefix,StringComparison.Ordinal)||!long.TryParse(line.AsSpan(prefix.Length),CultureInfo.InvariantCulture,out long time))return;
            int percent=(int)Math.Clamp(time/(length*10_000),0,99);
            if(percent==shown)return;
            shown=percent;SaveStage=$"Saving recording… {percent}%";Changed?.Invoke();
        });
        string probe=await ReplayEngine.RunToolAsync("ffprobe",["-v","error","-show_entries","format=duration:stream=codec_type","-of","json",output],TimeSpan.FromMinutes(1));
        using var info=JsonDocument.Parse(probe);
        bool picture=info.RootElement.GetProperty("streams").EnumerateArray().Any(stream=>stream.GetProperty("codec_type").GetString()=="video");
        if(!picture||!double.TryParse(info.RootElement.GetProperty("format").GetProperty("duration").GetString(),NumberStyles.Float,CultureInfo.InvariantCulture,out double actual)||actual<=0)
            throw new InvalidDataException("The finished file could not be verified.");
        string name="Recording "+Path.GetFileName(folder)[WorkPrefix.Length..].TrimEnd('x'),final=Path.Combine(root,name+".mp4");
        for(int copy=2;File.Exists(final);copy++)final=Path.Combine(root,$"{name} ({copy}).mp4");
        File.Move(output,final);
        DeleteWork(folder);
        PrivateLog.Write("recording.log",FormattableString.Invariant($"Saved {actual:F1}s, {bytes/1048576d:F0} MB, {tracks.Length} audio lanes in {timing.Elapsed.TotalSeconds:F1}s"));
        return final;
    }

    private static double WaveSeconds(AudioReplay.AudioTrackFile track)
    {
        using var reader=new BinaryReader(File.OpenRead(track.Path));
        reader.BaseStream.Position=28;
        int rate=reader.ReadInt32();
        return rate>0?(double)reader.BaseStream.Length/rate:0;
    }
    private static long FreeSpace(string path)=>new DriveInfo(Path.GetPathRoot(path)!).AvailableFreeSpace;
    private static void DeleteWork(string folder)
    {
        try{Directory.Delete(folder,true);}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){PrivateLog.Write("recording.log","Cleanup: "+e.Message);}
    }
    // The folder on disk is enough to finish later, so closing never has to wait here.
    public void Dispose(){stop?.Cancel();try{run.Wait(TimeSpan.FromSeconds(12));}catch(AggregateException){}}
}
