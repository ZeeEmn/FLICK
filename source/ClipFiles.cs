using System.Collections.Concurrent;
using System.Globalization;
using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace Flick;
// File operations are independent of capture. All writes remain inside the clip directory.
internal static class ClipFiles
{
    private sealed class Gate{internal readonly SemaphoreSlim Semaphore=new(1,1);internal int Users;}
    private static readonly object GateLock=new();
    private static readonly Dictionary<string,Gate> Gates=new(StringComparer.OrdinalIgnoreCase);
    private sealed class Lease(string path,Gate gate):IDisposable{private int released;public void Dispose(){if(Interlocked.Exchange(ref released,1)!=0)return;gate.Semaphore.Release();DropGate(path,gate);}}
    private static void DropGate(string path,Gate gate){lock(GateLock){if(--gate.Users==0){Gates.Remove(path);gate.Semaphore.Dispose();}}}
    private static string Owned(string path){
        string full=Path.GetFullPath(path),root=Path.GetFullPath(ReplayEngine.SaveFolder)+Path.DirectorySeparatorChar;
        if(!ClipCatalog.Folders().Any(folder=>full.StartsWith(Path.GetFullPath(folder)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))||!Path.GetExtension(full).Equals(".mp4",StringComparison.OrdinalIgnoreCase))throw new IOException("Select a clip from the FLICK clips folder.");
        if(File.Exists(full)&&(File.GetAttributes(full)&FileAttributes.ReparsePoint)!=0)throw new IOException("Linked clips cannot be edited or deleted here.");return full;
    }
    internal static async Task<IDisposable> AcquireAsync(string path,CancellationToken cancellation=default){
        path=Owned(path);Gate gate;lock(GateLock){if(!Gates.TryGetValue(path,out gate!))Gates[path]=gate=new();gate.Users++;}
        try{if(!await gate.Semaphore.WaitAsync(TimeSpan.FromSeconds(15),cancellation))throw new IOException("This clip is busy with another operation. Please try again when it finishes.");return new Lease(path,gate);}
        catch{DropGate(path,gate);throw;}
    }
    internal static async Task WaitForFileReleaseAsync(string path,TimeSpan timeout,CancellationToken cancellation=default){
        path=Owned(path);var clock=Stopwatch.StartNew();
        while(true){
            cancellation.ThrowIfCancellationRequested();
            try{using var file=new FileStream(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None);return;}
            catch(IOException e) when((e.HResult&0xffff) is 32 or 33){if(clock.Elapsed>=timeout)throw new IOException("The video file is still open. Close other players and try again.",e);}
            await Task.Delay(80,cancellation);
        }
    }
    internal static async Task DeleteAsync(string path){
        path=Owned(path);using var lease=await AcquireAsync(path);
        await Task.Run(()=>{File.Delete(path);string metadata=ReplayEngine.MetadataPath(path);File.Delete(metadata);File.Delete(ReplayEngine.ThumbnailPath(path));});
    }
    internal static async Task<string> RenameAsync(string path,string name)
    {
        path=Owned(path);
        name=name.Trim();
        if(name.EndsWith(".mp4",StringComparison.OrdinalIgnoreCase))name=name[..^4].TrimEnd();
        string stem=name.Split('.',2)[0].TrimEnd();
        if(name.Length==0||name.Length>251||name.EndsWith('.')||name.EndsWith(".saving",StringComparison.OrdinalIgnoreCase)||
            name.IndexOfAny(Path.GetInvalidFileNameChars())>=0||
            System.Text.RegularExpressions.Regex.IsMatch(stem,@"\A(?:CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|(?:COM|LPT)[1-9¹²³])\z",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase|System.Text.RegularExpressions.RegexOptions.CultureInvariant))
            throw new IOException("Enter a valid Windows filename for this clip.");

        string destination=Path.Combine(Path.GetDirectoryName(path)!,name+".mp4");
        using var lease=await AcquireAsync(path);
        return await Task.Run(()=>{
            if(path==destination)return path;
            if(!string.Equals(path,destination,StringComparison.OrdinalIgnoreCase)&&File.Exists(destination))
                throw new IOException("A clip with that name already exists in this folder.");
            File.Move(path,destination);
            if(!string.Equals(path,destination,StringComparison.OrdinalIgnoreCase))
            {
                try{MoveSidecar(ReplayEngine.MetadataPath(path),ReplayEngine.MetadataPath(destination));}
                catch(Exception e) when(e is IOException or UnauthorizedAccessException){PrivateLog.Write("clips.log","Rename metadata: "+e.Message);}
                try{MoveSidecar(ReplayEngine.ThumbnailPath(path),ReplayEngine.ThumbnailPath(destination));}
                catch(Exception e) when(e is IOException or UnauthorizedAccessException){PrivateLog.Write("clips.log","Rename preview: "+e.Message);}
            }
            return destination;
        });
    }
    private static void MoveSidecar(string source,string destination)
    {
        if(File.Exists(source))File.Move(source,destination,true);
        else File.Delete(destination);
    }
    internal sealed record AudioTrack(int Stream,int Ordinal,string Title);
    internal sealed record Info(double Duration,AudioTrack[] Audio,int Width=0,int Height=0);
    internal sealed record EditSegment(double Start,double End,VideoCrop? Crop=null);
    internal readonly record struct VideoSize(int Width,int Height)
    {
        internal bool Valid=>Width is >=2 and <=3840&&Height is >=2 and <=2160&&Width%2==0&&Height%2==0;
    }
    internal readonly record struct VideoCrop(double Left,double Top,double Right,double Bottom)
    {
        internal static VideoCrop Full=>new(0,0,1,1);
        internal (int X,int Y,int Width,int Height) Pixels(VideoSize source)
        {
            if(!double.IsFinite(Left)||!double.IsFinite(Top)||!double.IsFinite(Right)||!double.IsFinite(Bottom)||
                Left<0||Top<0||Right>1||Bottom>1||Left>=Right||Top>=Bottom||source.Width<2||source.Height<2)
                throw new InvalidDataException("Choose a valid crop inside the video.");
            static int Even(double value)=>(int)Math.Round(value/2)*2;
            int x=Math.Clamp(Even(Left*source.Width),0,(source.Width&~1)-2);
            int y=Math.Clamp(Even(Top*source.Height),0,(source.Height&~1)-2);
            int right=Math.Clamp(Even(Right*source.Width),x+2,source.Width&~1);
            int bottom=Math.Clamp(Even(Bottom*source.Height),y+2,source.Height&~1);
            return (x,y,right-x,bottom-y);
        }
    }
    internal static Task<Info> ProbeAsync(string path,CancellationToken cancellation=default)=>
        ReadOnlyVideo.ProbeAsync(Owned(path),cancellation);

    internal static async Task<string> SaveEditAsync(string input,IReadOnlyList<EditSegment> segments,VideoSize? resize,bool overwrite,
        IProgress<string>? progress=null,CancellationToken cancellation=default,IReadOnlyCollection<int>? keepAudio=null)
    {
        input=Owned(input);
        progress?.Report("Waiting for clip…");
        using var lease=await AcquireAsync(input,cancellation);
        var before=new FileInfo(input);
        long length=before.Length;
        DateTime modified=before.LastWriteTimeUtc;
        var info=await ProbeAsync(input,cancellation);
        var source=new VideoSize(info.Width,info.Height);
        var outputSize=resize??new VideoSize(info.Width&~1,info.Height&~1);
        if(!outputSize.Valid)throw new InvalidDataException("Choose an even output size up to 3840 × 2160.");
        if(segments.Count is <1 or >64)throw new InvalidDataException("Keep between 1 and 64 sections.");
        double previousEnd=0;
        foreach(var segment in segments)
        {
            if(!double.IsFinite(segment.Start)||!double.IsFinite(segment.End)||segment.Start<previousEnd||
                segment.End<=segment.Start||segment.End>info.Duration+.001)
                throw new InvalidDataException("The selected sections must be in order and inside the source clip.");
            if(segment.Crop is {} crop)_=crop.Pixels(source);
            previousEnd=segment.End;
        }
        var editable=AudioCompatibility.Editable(info.Audio);
        var selected=keepAudio is null?editable:editable.Where(track=>keepAudio.Contains(track.Ordinal)).ToArray();
        double expected=segments.Sum(segment=>segment.End-segment.Start);
        string id=Guid.NewGuid().ToString("N")[..8];
        string root=Path.GetDirectoryName(input)!;
        string name=Path.GetFileNameWithoutExtension(input);
        string temp=Path.Combine(root,$"{name}_{id}.saving.mp4");
        string output=overwrite?input:Path.Combine(root,$"{name}_edit_{id}.mp4");
        try
        {
            // Allow one short frame interval per join, plus container padding.
            double tolerance=.1+segments.Count*.04;
            var result=segments.Count==1&&segments[0].Crop is null&&outputSize==source
                ?await TryCopyEditAsync(input,info,segments[0],selected,temp,tolerance,progress,cancellation)
                :null;
            if(result is null)
            {
                File.Delete(temp);
                await EncodeEditAsync(input,info,outputSize,segments,selected,expected,temp,progress,cancellation);
                progress?.Report("Checking saved edit…");
                result=await ProbeAsync(temp,cancellation);
            }
            if(result.Width!=outputSize.Width||result.Height!=outputSize.Height||
                result.Audio.Length!=selected.Length+(selected.Length>1?1:0))
                throw new InvalidDataException("The edit could not be verified. The original was preserved.");
            if(selected.Length>1&&result.Audio[0].Title!=AudioCompatibility.MixTitle)
                throw new InvalidDataException("The playback mix could not be verified.");
            if(Math.Abs(result.Duration-expected)>tolerance)
                throw new InvalidDataException($"The edit is {result.Duration:F2}s. Expected {expected:F2}s.");
            if(overwrite)
            {
                progress?.Report("Validating video before replacing the original…");
                await ReplayEngine.RunToolAsync("ffmpeg",["-v","error","-xerror","-nostdin","-threads",DecodeThreads,"-i",temp,
                    "-map","0:v?","-map","0:a?","-f","null","-"],TimeSpan.FromMinutes(15),cancellation);
                await WaitForFileReleaseAsync(input,TimeSpan.FromSeconds(8),cancellation);
            }
            cancellation.ThrowIfCancellationRequested();
            before.Refresh();
            if(!before.Exists||before.Length!=length||before.LastWriteTimeUtc!=modified)
                throw new IOException("The source clip changed while editing. It has been preserved.");
            if(overwrite)
            {
                string backup=input+"."+id+".bak";
                progress?.Report("Replacing original…");
                var wait=Stopwatch.StartNew();
                while(true)
                {
                    cancellation.ThrowIfCancellationRequested();
                    try{File.Replace(temp,input,backup);break;}
                    catch(IOException e) when((e.HResult&0xffff) is 32 or 33)
                    {
                        if(wait.Elapsed>TimeSpan.FromSeconds(5))
                            throw new IOException("The original is still open in another program. It was preserved.",e);
                        await Task.Delay(100,cancellation);
                        before.Refresh();
                        if(!before.Exists||before.Length!=length||before.LastWriteTimeUtc!=modified)
                            throw new IOException("The source clip changed while editing. It has been preserved.");
                    }
                }
                try{File.Delete(ReplayEngine.ThumbnailPath(input));File.Delete(backup);}
                catch(Exception e) when(e is IOException or UnauthorizedAccessException)
                {PrivateLog.Write("clips.log","Edit cleanup: "+e.GetType().Name);}
            }
            else
            {
                cancellation.ThrowIfCancellationRequested();
                File.Move(temp,output);
            }
            try
            {
                await File.WriteAllTextAsync(ReplayEngine.MetadataPath(output),JsonSerializer.Serialize(new{
                    State="Edit saved",FullDecode="Pending",Sections=segments,Width=result.Width,Height=result.Height,
                    KeptAudioTracks=selected.Select(track=>track.Title),ActualSeconds=result.Duration,Created=DateTimeOffset.Now}));
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException)
            {PrivateLog.Write("clips.log","Edit metadata: "+e.GetType().Name);}
            return output;
        }
        finally
        {
            try{File.Delete(temp);}
            catch(Exception e) when(e is IOException or UnauthorizedAccessException)
            {PrivateLog.Write("clips.log","Edit temporary file: "+e.GetType().Name);}
        }
    }

    // Enough to be quick without taking over the PC while a game is running.
    private static readonly string DecodeThreads=Math.Clamp(Environment.ProcessorCount/3,2,4).ToString(CultureInfo.InvariantCulture);

    private static string Seconds(double value)=>value.ToString("0.######",CultureInfo.InvariantCulture);

    private static async Task<Info?> TryCopyEditAsync(string input,Info info,EditSegment segment,
        AudioTrack[] selected,string output,double tolerance,IProgress<string>? progress,CancellationToken cancellation)
    {
        AudioTrack[] mapped=selected;
        if(selected.Length>1)
        {
            // Reuse the original mix only when it represents exactly the retained lanes.
            if(info.Audio.Length!=selected.Length+1||info.Audio[0].Title!=AudioCompatibility.MixTitle||
                !info.Audio.Skip(1).SequenceEqual(selected))return null;
            mapped=info.Audio;
        }

        var args=new List<string>{"-v","error","-nostdin","-y"};
        bool wholeClip=segment.Start==0&&Math.Abs(segment.End-info.Duration)<=.001;
        if(!wholeClip)
        {
            string probe=await ReplayEngine.RunToolAsync("ffprobe",["-v","error","-select_streams","v:0",
                "-show_entries","format=start_time:packet=pts_time,flags","-of","json",input],TimeSpan.FromSeconds(30),cancellation);
            using var timing=JsonDocument.Parse(probe);
            if(!timing.RootElement.GetProperty("format").TryGetProperty("start_time",out var formatStart)||
                !double.TryParse(formatStart.GetString(),NumberStyles.Float,CultureInfo.InvariantCulture,out double origin)||
                Math.Abs(origin)>.001)return null;
            // A non-keyframe start needs a decode to preserve the edit point. The first picture of
            // a clip can sit slightly after zero, so an earlier start simply means "from the beginning".
            const double oneFrame=1/60d;
            double? keyframe=null;bool firstPicture=true;
            foreach(var packet in timing.RootElement.GetProperty("packets").EnumerateArray())
            {
                if(!packet.GetProperty("flags").GetString()!.StartsWith('K')||
                    !packet.TryGetProperty("pts_time",out var pts)||
                    !double.TryParse(pts.GetString(),NumberStyles.Float,CultureInfo.InvariantCulture,out double time))continue;
                bool first=firstPicture;firstPicture=false;
                if(first&&segment.Start<=time){keyframe=0;break;}
                if(Math.Abs(time-segment.Start)<=oneFrame){keyframe=time;break;}
                if(time>segment.Start+oneFrame)break;
            }
            if(keyframe is null)return null;
            if(keyframe>0)
                args.AddRange(["-ss",Seconds(keyframe.Value)]);
        }
        args.AddRange(["-i",input,"-map","0:v:0"]);
        for(int i=0;i<mapped.Length;i++)
        {
            args.AddRange(["-map",$"0:{mapped[i].Stream}"]);
            AudioCompatibility.Metadata(args,i,mapped[i].Title,i==0);
        }
        if(!wholeClip)args.AddRange(["-t",Seconds(segment.End-segment.Start)]);
        args.AddRange(["-c","copy","-movflags","+faststart",output]);
        progress?.Report("Copying clip without re-encoding…");
        try
        {
            await ReplayEngine.RunToolAsync("ffmpeg",args,TimeSpan.FromMinutes(15),cancellation);
            var result=await ProbeAsync(output,cancellation);
            return Math.Abs(result.Duration-(segment.End-segment.Start))<=tolerance?result:null;
        }
        catch(IOException)
        {
            return null;
        }
    }

    private static async Task EncodeEditAsync(string input,Info info,VideoSize outputSize,IReadOnlyList<EditSegment> segments,
        AudioTrack[] audio,double duration,string output,IProgress<string>? progress,CancellationToken cancellation)
    {
        EncoderChoice? hardware=null;
        try
        {
            var choice=EncoderCatalog.Detect("h264");
            if(!choice.Cpu)hardware=choice;
        }
        catch(Exception e) when(e is InvalidOperationException or IOException or System.Runtime.InteropServices.COMException)
        {PrivateLog.Write("clips.log","Edit encoder: "+e.Message);}
        if(hardware is not null)
        {
            try
            {
                await RunEditAsync(input,info,outputSize,segments,audio,duration,output,hardware,progress,cancellation);
                return;
            }
            catch(IOException e)
            {
                PrivateLog.Write("clips.log",$"GPU edit with {hardware.Name} failed, using the CPU: {e.Message}");
                File.Delete(output);
            }
        }
        await RunEditAsync(input,info,outputSize,segments,audio,duration,output,null,progress,cancellation);
    }

    private static string[] EditEncoderArguments(EncoderChoice? hardware)=>hardware?.Name switch
    {
        "h264_nvenc"=>["-c:v","h264_nvenc","-preset","p4","-profile:v","high","-rc","vbr","-cq","19","-b:v","0","-g","120"],
        "h264_amf"=>["-c:v","h264_amf","-quality","balanced","-rc","cqp","-qp_i","19","-qp_p","21","-g","120"],
        "h264_qsv"=>["-c:v","h264_qsv","-preset","medium","-global_quality","20","-g","120"],
        _=>["-c:v","libx264","-preset","veryfast","-crf","18","-threads:v","2"]
    };

    private static async Task RunEditAsync(string input,Info info,VideoSize outputSize,IReadOnlyList<EditSegment> segments,
        AudioTrack[] audio,double duration,string output,EncoderChoice? hardware,IProgress<string>? progress,CancellationToken cancellation)
    {
        var filters=new List<string>();
        var inputs=new List<string>();
        bool hasMix=audio.Length>1;
        var source=new VideoSize(info.Width,info.Height);
        string pixels=hardware is null?"yuv420p":"nv12";
        // Open the clip once per kept section so the removed parts are never decoded.
        // An edit with many short sections reads one continuous range instead.
        bool separate=segments.Count<=8;
        var reads=separate?segments.Select(segment=>(segment.Start,Length:segment.End-segment.Start)).ToArray()
            :[(segments[0].Start,Length:segments[^1].End-segments[0].Start)];
        for(int i=0;i<segments.Count;i++)
        {
            var segment=segments[i];
            int read=separate?i:0;
            string range=$"start={Seconds(segment.Start-reads[read].Start)}:end={Seconds(segment.End-reads[read].Start)}";
            string framing="";
            if(segment.Crop is {} crop)
            {
                var pixelsCrop=crop.Pixels(source);
                framing=$",crop={pixelsCrop.Width}:{pixelsCrop.Height}:{pixelsCrop.X}:{pixelsCrop.Y}";
            }
            if(framing.Length>0||outputSize!=source)
                framing+=$",scale={outputSize.Width}:{outputSize.Height}:force_original_aspect_ratio=decrease:force_divisible_by=2:reset_sar=1,"+
                    $"pad={outputSize.Width}:{outputSize.Height}:(ow-iw)/2:(oh-ih)/2";
            string video=$"[v{i}]";
            filters.Add($"[{read}:v:0]trim={range},setpts=PTS-STARTPTS{framing},format={pixels},setsar=1{video}");
            inputs.Add(video);
            // The bundled FFmpeg lacks asplit. Feed a second set of audio trims into the mix.
            foreach(string kind in hasMix?new[]{"a","m"}:["a"])
                for(int lane=0;lane<audio.Length;lane++)
                {
                    string label=$"[{kind}{i}_{lane}]";
                    filters.Add($"[{read}:{audio[lane].Stream}]apad=whole_dur={Seconds(reads[read].Length)},atrim={range},asetpts=PTS-STARTPTS{label}");
                    inputs.Add(label);
                }
        }
        string videoOutput="[outv]";
        var audioOutputs=Enumerable.Range(0,audio.Length).Select(i=>$"[outa{i}]").ToArray();
        var mixInputs=hasMix?Enumerable.Range(0,audio.Length).Select(i=>$"mixlane{i}").ToArray():Array.Empty<string>();
        filters.Add(string.Concat(inputs)+$"concat=n={segments.Count}:v=1:a={audio.Length+mixInputs.Length}"+
            videoOutput+string.Concat(audioOutputs)+string.Concat(mixInputs.Select(label=>$"[{label}]")));
        string graphPath=output+".filters";
        var args=new List<string>{"-v","error","-nostdin","-nostats","-progress","pipe:1"};
        foreach(var (start,length) in reads)
        {
            args.AddRange(["-threads",DecodeThreads]);
            if(start>0)args.AddRange(["-ss",Seconds(start)]);
            args.AddRange(["-t",Seconds(length),"-i",input]);
        }
        args.AddRange(["-filter_complex_threads","2","-/filter_complex",graphPath,"-map",videoOutput]);
        if(hasMix)
        {
            AudioCompatibility.AppendMixFilters(filters,mixInputs);
            args.AddRange(["-map","[flickmix]"]);
            AudioCompatibility.Metadata(args,0,AudioCompatibility.MixTitle,true);
        }
        for(int i=0;i<audio.Length;i++)
        {
            args.AddRange(["-map",audioOutputs[i]]);
            AudioCompatibility.Metadata(args,i+(hasMix?1:0),audio[i].Title,!hasMix&&i==0);
        }
        args.AddRange(EditEncoderArguments(hardware));
        args.AddRange(["-pix_fmt",pixels,"-fps_mode","passthrough"]);
        args.AddRange(AudioCompatibility.EncoderArguments);
        args.AddRange(["-movflags","+faststart",output]);
        progress?.Report("Exporting edit…");
        try
        {
            await File.WriteAllTextAsync(graphPath,string.Join(";",filters),cancellation);
            await ReplayEngine.RunToolAsync("ffmpeg",args,TimeSpan.FromMinutes(15),cancellation,line=>{
                const string prefix="out_time_us=";
                if(progress is not null&&line.StartsWith(prefix,StringComparison.Ordinal)&&
                    long.TryParse(line.AsSpan(prefix.Length),CultureInfo.InvariantCulture,out long microseconds))
                    progress.Report($"Exporting edit… {(int)Math.Clamp(microseconds/(duration*10_000),0,99)}%");
            });
        }
        finally
        {
            try{File.Delete(graphPath);}
            catch(Exception e) when(e is IOException or UnauthorizedAccessException)
            {PrivateLog.Write("clips.log","Edit filter cleanup: "+e.GetType().Name);}
        }
    }
}
