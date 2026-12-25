using System.Windows.Threading;

namespace Flick;

// Records why FLICK closed. A start line with no matching exit line means it was
// ended from outside (or crashed in native code) and Windows Event Viewer has the rest.
internal static class CrashLog
{
    private const string LogFile="crash.log";
    private const int AllowedPerMinute=5;
    private static readonly Queue<DateTime> recent=new();

    internal static void Write(string text)=>PrivateLog.Write(LogFile,text);

    internal static void Attach(System.Windows.Application app)
    {
        AppDomain.CurrentDomain.UnhandledException+=(_,e)=>Write("Fatal: "+e.ExceptionObject);
        TaskScheduler.UnobservedTaskException+=(_,e)=>{Write("Background task: "+e.Exception);e.SetObserved();};
        app.DispatcherUnhandledException+=OnInterfaceError;
        app.SessionEnding+=(_,e)=>Write("Windows is ending the session: "+e.ReasonSessionEnding);
    }

    // One interface error should not end a recording. Repeated errors still close FLICK.
    private static void OnInterfaceError(object sender,DispatcherUnhandledExceptionEventArgs e)
    {
        var now=DateTime.UtcNow;
        while(recent.Count>0&&now-recent.Peek()>TimeSpan.FromMinutes(1))recent.Dequeue();
        recent.Enqueue(now);
        e.Handled=recent.Count<=AllowedPerMinute;
        Write((e.Handled?"Interface error: ":"Too many interface errors, closing: ")+e.Exception);
    }
}
