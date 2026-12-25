using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;

namespace Flick;

// Mirrors FlickHealthData in native-capture/flick_health.h.
internal readonly record struct CaptureSample(long Heartbeat,long Copies,long LastCopy,long ReconnectingSince,bool PoolBusy);

// Decides whether a recorder that is still running has stopped recording. A still
// screen sends no video, so "no new video" alone is never treated as a failure.
// Counts one-second observations instead of clock time, so PC sleep cannot trip it.
internal sealed class CaptureHealth
{
    internal const int StallLimit=10,StartupLimit=25;
    // The encoder must finish a fragment within four seconds of full-rate video (240 frames).
    // Requiring twice that many frames keeps a nearly still screen from looking frozen.
    internal const int SilentOutputLimit=10,SilentFrameLimit=480;
    private const int SaveStallLimit=4;
    // The MP4 writer cannot represent a gap of about 36 minutes between two frames. Its clock then
    // stops for good. Replay history is five minutes at most, so nothing is lost by starting again sooner.
    internal const long LongestGap=10*60_000;
    private CaptureSample? previous;
    private long previousBytes;
    private int missing,frozen,busy,silent;
    private long unanswered;
    private double clockMark;
    private int clockStopped;

    internal string? Problem {get;private set;}
    internal bool Suspect=>Problem is not null||clockStopped>=SaveStallLimit||frozen>=SaveStallLimit||busy>=SaveStallLimit||silent>=SaveStallLimit&&unanswered>=SilentFrameLimit/2;

    internal void Observe(CaptureSample? sample,long bytes,double videoTime)
    {
        if(sample is not {} now)
        {
            if(++missing>=StartupLimit)Problem="the recorder did not start";
            return;
        }
        missing=0;
        bool idleGap=false;
        if(previous is {} last)
        {
            idleGap=last.LastCopy!=0&&now.LastCopy-last.LastCopy>=LongestGap;
            // New video must move the recording's own clock forward.
            if(videoTime>=clockMark+.5){clockMark=videoTime;clockStopped=0;}
            else if(bytes!=previousBytes)clockStopped++;
            frozen=now.Heartbeat==last.Heartbeat?frozen+1:0;
            busy=now.PoolBusy?busy+1:0;
            // Count only seconds where frames went in and nothing has come out since.
            if(bytes!=previousBytes){silent=0;unanswered=0;}
            else if(now.Copies!=last.Copies){silent++;unanswered+=now.Copies-last.Copies;}
        }
        previous=now;previousBytes=bytes;
        if(idleGap)Problem="the screen was idle for a long time";
        else if(clockStopped>=StallLimit)Problem="the recording clock stopped";
        else if(frozen>=StallLimit)Problem="the capture loop stopped responding";
        else if(busy>=StallLimit)Problem="the video encoder stopped responding";
        else if(silent>=SilentOutputLimit&&unanswered>=SilentFrameLimit)Problem="the recorder stopped producing video";
    }

    // Returns why the buffered footage should not be saved as the latest moment, or null.
    internal static string? StaleReason(CaptureSample? sample,bool suspect,long now,int seconds)
    {
        if(suspect)return "The recorder stopped responding and is restarting. No clip was saved, because it would have been old footage.";
        if(sample is not {} value||value.LastCopy==0)return null;
        if(value.ReconnectingSince!=0&&now-value.ReconnectingSince>15_000)
            return "FLICK is reconnecting to your display. No clip was saved, because it would have been old footage.";
        long age=now-value.LastCopy;
        return age>seconds*1000L?$"Nothing on the recorded screen has changed in the last {age/60_000+1} min, so there is no new footage to save.":null;
    }

    // Short waits first, then back off so a failing display cannot cause a restart storm.
    internal static TimeSpan RestartDelay(int failures)=>TimeSpan.FromSeconds(Math.Min(15,2*Math.Pow(2,Math.Clamp(failures,0,4))));

    [DllImport("kernel32.dll")] private static extern ulong GetTickCount64();
    internal static long Now=>(long)GetTickCount64();
}

internal sealed class CaptureHealthReader(int processId) : IDisposable
{
    private readonly object gate=new();
    private bool closed;
    private MemoryMappedFile? file;
    private MemoryMappedViewAccessor? view;

    internal CaptureSample? Read(){lock(gate)return closed?null:ReadCore();}
    private CaptureSample? ReadCore()
    {
        try
        {
            if(view is null)
            {
                file??=MemoryMappedFile.OpenExisting($"Local\\FLICK.Health.{processId}",MemoryMappedFileRights.Read);
                view=file.CreateViewAccessor(0,48,MemoryMappedFileAccess.Read);
            }
            if(view.ReadInt64(0)!=1)return null;
            return new(view.ReadInt64(8),view.ReadInt64(16),view.ReadInt64(24),view.ReadInt64(32),view.ReadInt64(40)!=0);
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){return null;}
    }

    public void Dispose(){lock(gate){closed=true;view?.Dispose();file?.Dispose();}}
}
