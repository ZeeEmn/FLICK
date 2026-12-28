using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Controls;

namespace Flick;
// No polling, render subscription or animation clock: only explicit state/geometry updates.
internal sealed class HudWindow : Window
{
    private System.Drawing.Rectangle cachedArea;
    private string? displayName;
    private void RefreshWorkArea()
    {
        var display=System.Windows.Forms.Screen.AllScreens.FirstOrDefault(screen=>
            string.Equals(screen.DeviceName,displayName,StringComparison.OrdinalIgnoreCase))
            ??System.Windows.Forms.Screen.PrimaryScreen;
        cachedArea=display?.WorkingArea??System.Drawing.Rectangle.Empty;
    }
    private bool geometryPending,closed;
    private readonly record struct HudState(bool Enabled,string Position,bool Active,bool Microphone,string? Display,bool Recording);
    private HudState? requested;
    private (int X,int Y,int Width,int Height,bool Visible)? placement;
    [DllImport("user32.dll",EntryPoint="GetWindowLongPtrW")]private static extern IntPtr GetStyle(IntPtr handle,int index);
    [DllImport("user32.dll",EntryPoint="SetWindowLongPtrW")]private static extern IntPtr SetStyle(IntPtr handle,int index,IntPtr value);
    [DllImport("user32.dll")]private static extern bool SetWindowPos(IntPtr handle,IntPtr after,int x,int y,int w,int h,uint flags);
    private readonly System.Windows.Shapes.Path replay=new(){Data=Geometry.Parse("M20,8 A9,9 0 1 0 21,16 M20,2 L20,9 L13,9 M8,8 L8,16 L15,12 Z"),StrokeThickness=1.5,Width=23,Height=23,Stretch=Stretch.Uniform},mic=new(){Data=Geometry.Parse("M8,5 C8,0 16,0 16,5 L16,12 C16,18 8,18 8,12 Z M4,11 L4,13 C4,23 20,23 20,13 L20,11 M12,22 L12,26"),StrokeThickness=1.5,Width=18,Height=23,Margin=new Thickness(10,0,0,0),Stretch=Stretch.Uniform};
    private static readonly Geometry RecordShape=Geometry.Parse("M12,5 A7,7 0 1 0 12.01,5 Z");
    private readonly Geometry replayShape;private bool lastRecording;
    private string corner="Top-Right";private bool? lastReplay,lastMic;
    internal HudWindow(){replayShape=replay.Data;Width=84;Height=40;WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.NoResize;AllowsTransparency=true;Background=Brushes.Transparent;ShowInTaskbar=false;ShowActivated=false;Topmost=true;IsHitTestVisible=false;Focusable=false;Opacity=1;
        var row=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center};row.Children.Add(replay);row.Children.Add(mic);Content=new Border{Background=new SolidColorBrush(Color.FromArgb(217,13,15,18)),CornerRadius=new CornerRadius(6),Padding=new Thickness(10,6,10,6),CacheMode=new BitmapCache{SnapsToDevicePixels=true},Child=row};
        SourceInitialized+=(_,_)=>{RefreshWorkArea();var handle=new WindowInteropHelper(this).Handle;long bits=GetStyle(handle,-20).ToInt64();SetStyle(handle,-20,new IntPtr(bits|0x8|0x20|0x80000|0x8000000|0x80));HwndSource.FromHwnd(handle)?.AddHook(Hook);Anchor();};Closed+=(_,_)=>closed=true;
    }
    private IntPtr Hook(IntPtr h,int m,IntPtr w,IntPtr l,ref bool handled){
        // Coalesce native broadcasts; ordinary HUD state/corner changes read the cache.
        if(m is 0x7e or 0x1a)QueueGeometryRefresh();else if(m==0x2e0)Dispatcher.BeginInvoke(Anchor);
        return IntPtr.Zero;
    }
    private void QueueGeometryRefresh(){if(geometryPending||closed)return;geometryPending=true;Dispatcher.BeginInvoke(()=>{geometryPending=false;if(closed)return;RefreshWorkArea();Anchor();});}
    private void Anchor(){IntPtr handle=new WindowInteropHelper(this).Handle;if(handle==IntPtr.Zero||closed||cachedArea.IsEmpty)return;var dpi=VisualTreeHelper.GetDpi(this);int w=(int)(Width*dpi.DpiScaleX),h=(int)(Height*dpi.DpiScaleY),pad=16;var area=cachedArea;int x=corner.EndsWith("Right",StringComparison.Ordinal)?area.Right-w-pad:area.Left+pad,y=corner.StartsWith("Bottom",StringComparison.Ordinal)?area.Bottom-h-pad:area.Top+pad;var next=(x,y,w,h,IsVisible);if(placement==next)return;if(SetWindowPos(handle,new IntPtr(-1),x,y,w,h,0x10|(IsVisible?0x40u:0u)))placement=next;}
    internal void Update(bool enabled,string position,bool active,bool microphone,string? display=null,bool recording=false)
    {
        if(closed)return;
        var next=new HudState(enabled,position,active,microphone,display,recording);
        if(requested==next)return;
        requested=next;
        bool displayChanged=displayName!=display;
        if(displayChanged){displayName=display;RefreshWorkArea();}
        if(corner!=position||displayChanged){corner=position;if(IsVisible)Anchor();}
        if(lastReplay!=active||lastRecording!=recording)
        {
            lastReplay=active;lastRecording=recording;
            replay.Data=recording?RecordShape:replayShape;
            replay.Stroke=active||recording?ThemePalette.AccentText:ThemePalette.Muted;
            replay.Fill=recording?ThemePalette.AccentText:null;
        }
        if(lastMic!=microphone){lastMic=microphone;mic.Stroke=microphone?ThemePalette.AccentText:ThemePalette.Muted;}
        if(enabled&&!IsVisible){Show();Anchor();}
        else if(!enabled&&IsVisible){Hide();}
    }
}
