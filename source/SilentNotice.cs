using System.Reflection;
using System.Runtime.InteropServices;
using Forms=System.Windows.Forms;

namespace Flick;

// A tray notification without a sound, which the normal one cannot do. Stays quiet while a game, video or
// presentation fills the screen, and when Windows is set to not disturb.
internal static class SilentNotice
{
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    private struct NotifyIconData
    {
        public int Size;public IntPtr Window;public uint Id,Flags,CallbackMessage;public IntPtr Icon;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)] public string Tip;
        public uint State,StateMask;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=256)] public string Info;
        public uint Version;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=64)] public string InfoTitle;
        public uint InfoFlags;public Guid Item;public IntPtr BalloonIcon;
    }
    [DllImport("shell32.dll",CharSet=CharSet.Unicode)] private static extern bool Shell_NotifyIconW(uint message,ref NotifyIconData data);
    [DllImport("shell32.dll")] private static extern int SHQueryUserNotificationState(out int state);
    private const uint Modify=1,ShowInfo=0x10,InfoIcon=1,NoSound=0x10,RespectQuietTime=0x80;

    // 2 full-screen app, 3 exclusive full-screen game, 4 presentation.
    internal static bool ScreenIsBusy()=>SHQueryUserNotificationState(out int state)==0&&state is 2 or 3 or 4;

    internal static bool Show(Forms.NotifyIcon tray,string title,string text)
    {
        if(ScreenIsBusy())return false;
        const BindingFlags Hidden=BindingFlags.Instance|BindingFlags.NonPublic;
        if(typeof(Forms.NotifyIcon).GetField("_window",Hidden)?.GetValue(tray) is not Forms.NativeWindow window||
            typeof(Forms.NotifyIcon).GetField("_id",Hidden)?.GetValue(tray) is not uint id||window.Handle==IntPtr.Zero)return false;
        var data=new NotifyIconData{Size=Marshal.SizeOf<NotifyIconData>(),Window=window.Handle,Id=id,Flags=ShowInfo,Tip="",
            Info=text,InfoTitle=title,InfoFlags=InfoIcon|NoSound|RespectQuietTime};
        return Shell_NotifyIconW(Modify,ref data);
    }
}
