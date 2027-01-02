using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Orientation=System.Windows.Controls.Orientation;

namespace Flick;
// Two independent views share one recorder. Rendering and polling stop while hidden.
internal sealed partial class Shell : Window
{
    private readonly ReplayEngine engine;
    private readonly SaveAdmission saveAdmission=new();
    private readonly List<WeakReference<ReplaySaveButton>> saveButtons=new();
    private readonly List<WeakReference<ShortcutField>> shortcutFields=new();
    private readonly List<WeakReference<QualityControls>> qualityControls=new();
    private int saveState;private Guid saveRequest;
    private ShortcutField? listeningField;
    private Action<string>? uiEngineChanged;private Action? uiClipsChanged;
    private bool uiObserved;private int refreshQueued;
    public event Func<string[],bool[]>? ShortcutApplyRequested;
    public event Action<bool>? ShortcutCaptureStateChanged;
    public event Action<string>? SavedClipNotification;
    internal event Action? ViewSettingsChanged;
    internal ProductSettings Preferences=>preferences;
    private readonly Action exit;
    private readonly bool inspection;
    private readonly ProductSettings preferences;
    private readonly Border overlaySurface=new();
    private readonly ContentControl overlayBody=new();
    private readonly ContentControl homeBody=new();
    private readonly Grid overlayRoot=new();
    private Grid? homeRoot;
    private readonly Grid homeWorkspace=new();
    private readonly Dictionary<string,Button> homeTabs=new();
    private string homeSettingsSection="General",overlaySettingsSection="General";
    private DxgiDisplays.Option[]? displayOptions;
    private readonly TranslateTransform slide=new();
    private readonly DispatcherTimer preferenceTimer=new(){Interval=TimeSpan.FromMilliseconds(350)};
    private readonly DispatcherTimer dismissTimer=new(){Interval=TimeSpan.FromMilliseconds(16)};
    private readonly DispatcherTimer autoTimer=new(){Interval=TimeSpan.FromSeconds(2)};
    private readonly DispatcherTimer autoResumeTimer=new(){Interval=TimeSpan.FromMinutes(2)};
    private bool notifyAutoResume;
    private Window? home;
    private Window? clipViewer;
    private readonly Dictionary<string,EditExport> editExports=new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string,string> editExportErrors=new(StringComparer.OrdinalIgnoreCase);

    private sealed class EditExport(bool overwrite) : INotifyPropertyChanged
    {
        public bool Overwrite { get; }=overwrite;
        public string Stage { get; private set; }="Preparing export…";
        public int Percent { get; private set; }
        public bool Indeterminate { get; private set; }=true;
        public Task Completion { get; set; }=Task.CompletedTask;
        public CancellationTokenSource Cancellation { get; }=new();
        public string? Output { get; private set; }
        public bool CanCancel=>Output is null&&!Cancellation.IsCancellationRequested&&!Completion.IsCompleted;
        public event PropertyChangedEventHandler? PropertyChanged;

        public void Cancel()
        {
            if(!CanCancel)return;
            Cancellation.Cancel();
            SetStage("Cancelling export…");
        }

        public void Complete(string output)
        {
            Output=output;
            SetStage("Updating Clips…");
        }

        public void Report(string stage)
        {
            if(CanCancel)SetStage(stage);
        }

        private void SetStage(string stage)
        {
            if(stage==Stage)return;
            Stage=stage;
            int percent=0;
            Indeterminate=!stage.EndsWith('%')||!int.TryParse(stage.AsSpan(stage.LastIndexOf(' ')+1).TrimEnd('%'),out percent);
            Percent=percent;
            PropertyChanged?.Invoke(this,new PropertyChangedEventArgs(null));
        }
    }
    private bool armed=true,changing,wasDown,overlayWanted;
    private volatile bool quitting;
    private int transition;
    private Task? startupTask;
    private bool wgcFallback;
    private Storyboard? presentation;
    private IntPtr overlayForeground;
    private DateTime retryAfter;
    private string tab="Capture",homeTab="Capture",hotkeyWarning="",captureNotice="Starting replay…";
    private EventHandler? presentationReady;
    private string lastStartError="";
    private readonly Dictionary<string,Action> stateUpdates=new();
    private static readonly Brush Lime=ThemePalette.Accent;
    private static readonly Brush Muted=ThemePalette.Muted;
    public event Action<string,string>? ShortcutsChanged;
    public event Action<string>? NotificationRequested;
    private readonly CancellationTokenSource updateLifetime=new();
    private readonly List<WeakReference<Button>> updateButtons=new();
    private UpdateResult? updateResult;
    private bool updateBusy,quietCheck;
    private readonly DispatcherTimer updateTimer=new(DispatcherPriority.Background){Interval=TimeSpan.FromMinutes(30)};
    private Func<CancellationToken,Task<UpdateResult>> findUpdate=UpdateChecker.CheckAsync;
    internal event Action<string>? UpdateFound;
    private Window? updateWindow;
    internal bool UpdateInstalling {get;private set;}
    private TaskCompletionSource? pendingReplaySave;
    public string PanelShortcut=>preferences.PanelShortcut;
    public string SaveShortcut=>preferences.SaveShortcut;
    public string ScreenshotShortcut=>preferences.ScreenshotShortcut;
    internal const int ShortcutCount=5;
    private string[] AllShortcuts=>[PanelShortcut,SaveShortcut,ScreenshotShortcut,preferences.QuickShortcut,preferences.RecordShortcut];
    // What to register with Windows. The quick shortcut is left free for other apps while it is off.
    internal string[] Shortcuts=>preferences.QuickSeconds>0?AllShortcuts:[..AllShortcuts[..3],"",..AllShortcuts[4..]];
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window,out uint process);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out PointNative point);
    [StructLayout(LayoutKind.Sequential)] private struct PointNative{public int X,Y;}
    public Shell(ReplayEngine engine,Action exit,bool inspectionOnly=false)
    {
        this.engine=engine;this.exit=exit;inspection=inspectionOnly;preferences=inspection?new():ProductSettings.Load();
        if(!inspection)Microsoft.Win32.SystemEvents.DisplaySettingsChanged+=DisplaySettingsChanged;
        ThemePalette.Apply(preferences.AccentHex,inspection?"FLICK Slate":preferences.ThemeVariant);
        Title="FLICK Overlay";Opacity=1;Visibility=Visibility.Hidden;Width=430;Height=900;WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.NoResize;
        ShowActivated=false;ShowInTaskbar=false;Topmost=true;Background=Brush("#07080A");Foreground=ThemePalette.Foreground;
        FontFamily=Typography.Inter;FontSize=12;FontWeight=FontWeights.Medium;
        Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/FLICK;component/Theme.xaml",UriKind.Relative)});
        Icon=BitmapFrame.Create(new Uri(Path.Combine(AppContext.BaseDirectory,"Assets","flick.ico")));
        overlaySurface.CornerRadius=new CornerRadius(0);overlaySurface.ClipToBounds=true;overlaySurface.Background=Brush("#07080A");overlaySurface.RenderTransform=slide;overlaySurface.CacheMode=new BitmapCache{SnapsToDevicePixels=true};overlaySurface.Opacity=0;slide.X=-OverlaySlide;
        var grid=new Grid();grid.RowDefinitions.Add(new(){Height=GridLength.Auto});grid.RowDefinitions.Add(new());grid.RowDefinitions.Add(new(){Height=GridLength.Auto});
        grid.Children.Add(Header(false));Grid.SetRow(overlayBody,1);overlayBody.Margin=new Thickness(20);grid.Children.Add(overlayBody);
        var footer=new StackPanel{Margin=new Thickness(20)};var save=SaveButton();save.Height=46;footer.Children.Add(save);
        var pause=Button("",()=>_=ToggleReplayAsync());footer.Children.Add(pause);
        var status=Text("",11);status.Foreground=Muted;footer.Children.Add(status);
        stateUpdates["footer"]=()=>{SetPauseContent(pause);status.Text=hotkeyWarning.Length>0?hotkeyWarning:recorder.Active?"Recording your screen. Instant replay is off.":engine.Active?(engine.Reconnecting?"Reconnecting to your display…":"Replay ready"):armed?captureNotice:"Replay paused";};
        Grid.SetRow(footer,2);grid.Children.Add(footer);overlaySurface.Child=grid;
        overlayRoot.Children.Add(new Border{ClipToBounds=true,Child=overlaySurface});Content=overlayRoot;
        SourceInitialized+=(_,_)=>{
            OverlayWindow.SetMouseOnly(this,true);
            if(HwndSource.FromHwnd(new WindowInteropHelper(this).Handle) is not {} source)return;
            source.AddHook(Hook);
            // Avoids a light flash before the first frame is drawn.
            if(source.CompositionTarget is {} target&&Background is SolidColorBrush fill)target.BackgroundColor=fill.Color;
        };
        Closing+=(_,e)=>{if(!quitting){e.Cancel=true;HidePanel();}};
        PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape){if(listeningField is not null)listeningField.CancelCapture();else HidePanel();e.Handled=true;}};
        PreviewGotKeyboardFocus+=(_,e)=>{if(listeningField is null)e.Handled=true;};
        dismissTimer.Tick+=(_,_)=>{
            IntPtr foreground=GetForegroundWindow();
            if(foreground!=IntPtr.Zero&&foreground!=overlayForeground){GetWindowThreadProcessId(foreground,out uint process);if(process!=Environment.ProcessId||(home is not null&&foreground==new WindowInteropHelper(home).Handle)){HidePanel();return;}}
            bool down=(GetAsyncKeyState(1)&0x8000)!=0;
            if(down&&!wasDown&&GetCursorPos(out var point)){
                var dpi=VisualTreeHelper.GetDpi(this);var rect=new Rect(Left*dpi.DpiScaleX,Top*dpi.DpiScaleY,ActualWidth*dpi.DpiScaleX,ActualHeight*dpi.DpiScaleY);
                if(!rect.Contains(point.X,point.Y))HidePanel();
            }
            wasDown=down;
        };
        autoTimer.Tick+=async(_,_)=>{if(IsVisible||home?.IsVisible==true)UpdateStates();if(!inspection&&armed&&!changing)await EnsureReplayAsync();};
        autoResumeTimer.Tick+=async(_,_)=>{
            if(changing)return;
            autoResumeTimer.Stop();
            if(inspection||!preferences.AutoResumeReplay||!CanChangeCaptureSettings)return;
            notifyAutoResume=true;
            await ToggleReplayAsync();
        };
        uiEngineChanged=message=>Dispatcher.BeginInvoke(()=>{if(!quitting&&(IsVisible||home?.IsVisible==true))UpdateStates();});
        uiClipsChanged=()=>{if(quitting||Dispatcher.HasShutdownStarted||Interlocked.Exchange(ref refreshQueued,1)!=0)return;Dispatcher.BeginInvoke(DispatcherPriority.Background,()=>{Interlocked.Exchange(ref refreshQueued,0);if(quitting)return;if(home?.IsVisible==true&&homeTab is "Clips" or "Capture" or "Record")ShowHomeTab(homeTab);if(IsVisible&&tab=="Clips")ShowTab("Clips");});};
        preferenceTimer.Tick+=async(_,_)=>{preferenceTimer.Stop();try{await Task.Run(preferences.Save);}catch(Exception e){Log(e.Message);}};
        overlayBody.Content=overlayPages;homeBody.Content=homePages;
        InitializeRecording();
        ShowTab("Capture");_=engine.RefreshGalleryAsync();
    }
    internal async Task BeginBackgroundAsync(){if(inspection)return;try{await Task.Run(()=>StorageLocations.Set(preferences.StoragePath));}catch(Exception e){NotificationRequested?.Invoke("Storage unavailable: "+e.Message);}try{preferences.ApplyStartup();}catch(Exception e){Log(e.Message);}_=Task.Run(recorder.Recover);autoTimer.Start();var start=EnsureReplayAsync();await Dispatcher.InvokeAsync(WarmOverlayLayout,DispatcherPriority.Background);await start;}
    private async Task EnsureReplayAsync()
    {
        if(changing||!armed||engine.Active||engine.IsSaving||DateTime.UtcNow<retryAfter||DateTime.UtcNow<engine.RestartAfterUtc)return;
        changing=true;captureNotice="Starting replay…";
        try{
            await engine.StopAsync();
            string backend=wgcFallback?WgcCapture.Dxgi:preferences.CaptureBackend;
            var display=preferences.CaptureDisplay is null?null:DxgiDisplays.Choose(DxgiDisplays.Options(),preferences.CaptureDisplay);
            var settings=new CaptureSettings(preferences.Profile,preferences.Seconds,preferences.Desktop,preferences.Mic,preferences.InputId,display?.DeviceName,backend,"h264",preferences.AudioSources.ToArray(),preferences.FrameRate);
            var start=Task.Run(()=>StartCaptureAsync(settings));
            startupTask=start;
            if(await start){
                wgcFallback=true;
                if(!quitting)NotificationRequested?.Invoke("Windows Graphics Capture (Beta) could not start. Using DXGI for this replay session.");
            }
            // Audio devices can appear after FLICK at sign-in. Video keeps running and AudioReplay keeps trying them.
            if(!quitting)try{engine.SetAudio(preferences.Desktop,preferences.Mic);}catch(Exception e){Log("Audio unavailable: "+e.Message);}
            if(notifyAutoResume&&engine.Active&&!quitting){
                notifyAutoResume=false;
                NotificationRequested?.Invoke("Replay resumed automatically.");
            }
            lastStartError="";captureNotice="Waiting for display…";
        }catch(Exception e){retryAfter=DateTime.UtcNow.AddSeconds(e is FileNotFoundException?10:2);captureNotice=e is FileNotFoundException?"Installation incomplete — extract the entire release ZIP.":"Display unavailable — retrying automatically…";if(lastStartError!=e.Message){lastStartError=e.Message;Log(e.ToString());NotificationRequested?.Invoke(e.Message);}}
        finally{changing=false;if(IsVisible||home?.IsVisible==true)UpdateStates();}
    }
    private async Task<bool> StartCaptureAsync(CaptureSettings settings)
    {
        if(settings.CaptureApi!=WgcCapture.Beta){engine.Start(settings);return false;}
        try{
            engine.Start(settings);
            await engine.WaitForWgcReadyAsync();
            return false;
        }catch(Exception e) when(e is IOException or InvalidOperationException or TimeoutException or Win32Exception){
            Log("WGC startup failed: "+e.Message);
            try{await engine.StopAsync();}
            catch(Exception stopError) when(stopError is IOException or InvalidDataException){Log("WGC shutdown: "+stopError.Message);}
            if(!quitting)engine.Start(settings with{CaptureApi=WgcCapture.Dxgi});
            return true;
        }
    }
    private static Brush Brush(string color)=>ThemePalette.Resolve(color);
    private static TextBlock Text(string text,double size=12)=>new(){Text=text,FontSize=size,TextWrapping=TextWrapping.Wrap,Foreground=ThemePalette.Foreground,Margin=new Thickness(0,4,0,4)};
    private static Button Button(string text,Action action){var b=new Button{Content=text,FontWeight=FontWeights.SemiBold};b.Click+=(_,_)=>action();return b;}
    private static Border Framed(UIElement child)=>new(){Background=ThemePalette.Panel,CornerRadius=new CornerRadius(10),Padding=new Thickness(16,12,16,14),Margin=new Thickness(0,12,0,0),Child=child};
    private static Border Card(UIElement child)=>new(){Background=ThemePalette.Panel,CornerRadius=new CornerRadius(12),Padding=new Thickness(10),Margin=new Thickness(0,8,10,8),Child=child};
    private static readonly Dictionary<string,Geometry> icons=new();
    private static Geometry IconShape(string data){if(!icons.TryGetValue(data,out var shape)){shape=Geometry.Parse(data);shape.Freeze();icons.Add(data,shape);}return shape;}
    private static void RoundClip(FrameworkElement element){void Update(){element.Clip=new RectangleGeometry(new Rect(0,0,Math.Max(0,element.ActualWidth),Math.Max(0,element.ActualHeight)),12,12);}element.SizeChanged+=(_,_)=>Update();element.Loaded+=(_,_)=>Update();}
    private static Button IconButton(string geometry,string tooltip,Brush color,Action action){var b=new Button{ToolTip=tooltip,Width=32,Height=32,Padding=new Thickness(7)};b.SetResourceReference(StyleProperty,"ToolButton");b.Click+=(_,_)=>action();b.Content=new System.Windows.Shapes.Path{Data=IconShape(geometry),Stroke=color,StrokeThickness=1.6,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,Stretch=Stretch.Uniform};return b;}
    private static bool InsideButton(DependencyObject? element){while(element is not null){if(element is System.Windows.Controls.Primitives.ButtonBase)return true;element=VisualTreeHelper.GetParent(element);}return false;}
    private static StackPanel HeaderBrand()
    {
        var brand=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
        brand.Children.Add(new Border{Width=26,Height=26,CornerRadius=new CornerRadius(7),Background=ThemePalette.Accent,Margin=new Thickness(0,0,9,0),Child=new System.Windows.Shapes.Path{Data=IconShape("M14,1 L3,13 L10,13 L6,23 L21,8 L13,8 Z"),Fill=ThemePalette.OnAccent,Width=13,Height=16,Stretch=Stretch.Uniform}});
        var name=Text("FLICK",14);name.FontWeight=FontWeights.SemiBold;brand.Children.Add(name);
        return brand;
    }
    internal static UIElement DialogHeader(Window window,string title)
    {
        var row=new DockPanel{Background=ThemePalette.Surface,Margin=new Thickness(20,10,16,10),MinHeight=44};
        var close=IconButton("M2,2 L14,14 M14,2 L2,14","Close",Muted,window.Close);
        System.Windows.Automation.AutomationProperties.SetName(close,"Close");
        DockPanel.SetDock(close,Dock.Right);row.Children.Add(close);
        var brand=HeaderBrand();DockPanel.SetDock(brand,Dock.Left);row.Children.Add(brand);
        var caption=Text(title,13);caption.VerticalAlignment=VerticalAlignment.Center;caption.Margin=new Thickness(16,0,0,0);row.Children.Add(caption);
        row.MouseLeftButtonDown+=(_,e)=>{if(!InsideButton(e.OriginalSource as DependencyObject)){try{window.DragMove();}catch(InvalidOperationException){}}};
        return new Border{BorderBrush=ThemePalette.Divider,BorderThickness=new Thickness(0,0,0,1),Child=row};
    }
    private UIElement Header(bool dashboard)
    {
        var row=new Grid{Background=Brush("#07080A"),Margin=new Thickness(20,10,16,10),MinHeight=44};row.ColumnDefinitions.Add(new());row.ColumnDefinitions.Add(new(){Width=GridLength.Auto});row.ColumnDefinitions.Add(new());
        row.Children.Add(HeaderBrand());
        if(dashboard){var tabs=Tabs(true);Grid.SetColumn(tabs,1);row.Children.Add(tabs);row.MouseLeftButtonDown+=(_,e)=>{if(!InsideButton(e.OriginalSource as DependencyObject)){try{home?.DragMove();}catch(InvalidOperationException){}}};}
        var tools=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
        if(dashboard)tools.Children.Add(IconButton("M2,8 L14,8","Minimize",Muted,()=>{if(home is not null)home.WindowState=WindowState.Minimized;}));
        tools.Children.Add(IconButton("M2,2 L14,14 M14,2 L2,14","Hide FLICK",Muted,()=>{if(dashboard)home?.Hide();else HidePanel();}));Grid.SetColumn(tools,2);row.Children.Add(tools);
        return new Border{BorderBrush=ThemePalette.Divider,BorderThickness=new Thickness(0,0,0,1),Child=row};
    }
    private UIElement Tabs(bool dashboard)
    {
        var row=new StackPanel{Orientation=Orientation.Horizontal};
        foreach(string name in TabNames){var b=Button(name,()=>{if(dashboard)ShowHomeTab(name);else ShowTab(name);});b.Content=Glyph.Labelled(TabIcon(name),name);System.Windows.Automation.AutomationProperties.SetName(b,name);b.Padding=new Thickness(dashboard?16:9,10,dashboard?16:9,10);b.Background=(dashboard?homeTab:tab)==name?Brush("#1B2026"):Brushes.Transparent;b.Foreground=(dashboard?homeTab:tab)==name?ThemePalette.Foreground:Muted;b.BorderBrush=Brushes.Transparent;if(dashboard)homeTabs[name]=b;row.Children.Add(b);}return row;
    }
    private UIElement Page(bool dashboard,string name)
    {
        var page=new Grid();page.RowDefinitions.Add(new(){Height=GridLength.Auto});page.RowDefinitions.Add(new());if(!dashboard)page.Children.Add(Tabs(false));
        var view=name=="Capture"?CaptureView(dashboard):name=="Clips"?ClipsView(dashboard):name=="Record"?RecordView(dashboard):SettingsView(dashboard);
        if(name=="Settings"){Grid.SetRow(view,1);page.Children.Add(view);return page;}
        var scroll=new SmoothScrollViewer{VerticalScrollBarVisibility=name=="Clips"?ScrollBarVisibility.Disabled:ScrollBarVisibility.Hidden,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,VerticalContentAlignment=VerticalAlignment.Stretch,Content=view};
        if((name is "Capture" or "Clips"||dashboard&&name=="Record") && view is FrameworkElement element)element.SetBinding(dashboard&&name is "Capture" or "Record"?HeightProperty:MinHeightProperty,new System.Windows.Data.Binding("ViewportHeight"){Source=scroll});
        Grid.SetRow(scroll,1);page.Children.Add(scroll);return page;
    }
    // Pages stay alive between tab changes. A page is rebuilt only when something it was built from has changed.
    private sealed record PageState(object? Clips,int Exports,int Settings);
    private readonly Dictionary<(bool Dashboard,string Name),(UIElement View,PageState State)> pages=new();
    private readonly Grid homePages=new(),overlayPages=new();
    private int exportVersion,settingsVersion;
    private void ShowPage(bool dashboard,string name)
    {
        var host=dashboard?homePages:overlayPages;
        // Only the Home capture page and the Clips pages show clips.
        bool showsClips=name=="Clips"||dashboard&&name is "Capture" or "Record";
        var state=new PageState(showsClips?engine.Gallery:null,showsClips?exportVersion:0,name=="Settings"?settingsVersion:0);
        bool known=pages.TryGetValue((dashboard,name),out var page);
        if(!known||page.State!=state)
        {
            var view=Page(dashboard,name);
            if(known)host.Children.Remove(page.View);
            host.Children.Add(view);
            pages[(dashboard,name)]=page=(view,state);
        }
        foreach(UIElement child in host.Children)child.Visibility=ReferenceEquals(child,page.View)?Visibility.Visible:Visibility.Collapsed;
        UpdateStates();
    }
    private void ShowTab(string name)
    {
        if(name!=tab)listeningField?.CancelCapture();
        Width=name=="Settings"?Math.Min(780,SystemParameters.WorkArea.Width):430;
        tab=name;ShowPage(false,name);
    }
    private void ShowHomeTab(string name)
    {
        if(name!=homeTab){clipViewer?.Close();listeningField?.CancelCapture();}
        homeTab=name;
        foreach(var p in homeTabs){p.Value.Background=p.Value.BorderBrush=p.Key==name?ThemePalette.Secondary:Brushes.Transparent;p.Value.Foreground=p.Key==name?ThemePalette.Foreground:Muted;}
        ShowPage(true,name);
    }
    public void ShowHome()
    {
        if(home is {IsVisible:true,IsEnabled:false}&&clipViewer is {IsVisible:true}){clipViewer.Activate();return;}
        if(overlayWanted||IsVisible)HidePanel();
        if(home is null){
            home=new Window{Title="FLICK Home",WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,Width=Math.Min(1160,SystemParameters.WorkArea.Width),Height=Math.Min(790,SystemParameters.WorkArea.Height),WindowStartupLocation=WindowStartupLocation.CenterScreen,Background=Brush("#07080A"),Foreground=Foreground,FontFamily=FontFamily,FontSize=12,FontWeight=FontWeights.Medium,Icon=Icon};
            home.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/FLICK;component/Theme.xaml",UriKind.Relative)});
            System.Windows.Shell.WindowChrome.SetWindowChrome(home,new System.Windows.Shell.WindowChrome{CaptionHeight=0,ResizeBorderThickness=new Thickness(0),GlassFrameThickness=new Thickness(0),CornerRadius=new CornerRadius(0)});
            homeRoot=new Grid{Background=Brush("#07080A")};var layout=new Grid();layout.RowDefinitions.Add(new(){Height=GridLength.Auto});layout.RowDefinitions.Add(new());layout.RowDefinitions.Add(new(){Height=GridLength.Auto});layout.Children.Add(Header(true));var footer=new DockPanel();var feedback=FeedbackButton();DockPanel.SetDock(feedback,Dock.Right);footer.Children.Add(feedback);footer.Children.Add(VersionLabel());footer.Children.Add(PatchNotesButton());footer.Children.Add(UpdateButton());var footerFrame=new Border{BorderBrush=ThemePalette.Divider,BorderThickness=new Thickness(0,1,0,0),Child=footer};Grid.SetRow(footerFrame,2);layout.Children.Add(footerFrame);homeWorkspace.Margin=new Thickness(28,8,28,20);homeWorkspace.Children.Add(homeBody);Grid.SetRow(homeWorkspace,1);layout.Children.Add(homeWorkspace);homeRoot.Children.Add(layout);RoundClip(homeRoot);home.Background=Brush("#07080A");home.SourceInitialized+=(_,_)=>OverlayWindow.Round(home);home.SizeChanged+=(_,_)=>OverlayWindow.Round(home);home.Content=new Border{Background=Brush("#07080A"),CornerRadius=new CornerRadius(12),Child=homeRoot};home.StateChanged+=(_,_)=>{if(home.WindowState==WindowState.Minimized){ReleaseEditors();ObserveUi(false);}};
            home.IsVisibleChanged+=(_,_)=>{if(!home.IsVisible){ReleaseEditors();if(!IsVisible)ObserveUi(false);}};
            home.Closing+=(_,e)=>{if(!quitting){e.Cancel=true;home.Hide();}};
        }
        ObserveUi(true);_=engine.RefreshGalleryAsync();ShowHomeTab(homeTab);home.Show();OverlayWindow.RestoreHome(home);if(!inspection)autoTimer.Start();
    }
    private UIElement CaptureView(bool dashboard)
    {
        var root=new Grid();root.RowDefinitions.Add(new(){Height=GridLength.Auto});root.RowDefinitions.Add(new());
        var headingArea=new StackPanel{Margin=new Thickness(0,0,0,8)};root.Children.Add(headingArea);
        var targetRow=new DockPanel{Margin=new Thickness(0,6,0,0)};var badge=Text("● IDLE",10);badge.Foreground=Muted;badge.FontWeight=FontWeights.Bold;DockPanel.SetDock(badge,Dock.Right);targetRow.Children.Add(badge);
        if(!dashboard){headingArea.Children.Add(targetRow);headingArea.Children.Add(CaptureDisplayPicker(false));}
        stateUpdates[dashboard?"home-target":"overlay-target"]=()=>{badge.Text=LiveCommandCanvas.StateLabel(engine);badge.Foreground=engine.Active?ThemePalette.AccentText:Muted;badge.Effect=null;};
        var columns=new Grid();columns.ColumnDefinitions.Add(new());if(dashboard)columns.ColumnDefinitions.Add(new(){Width=new GridLength(350)});
        var controls=new Grid{Margin=new Thickness(dashboard?24:4,0,4,8)};
        if(!dashboard)controls.RowDefinitions.Add(new(){Height=GridLength.Auto});
        controls.RowDefinitions.Add(new(){Height=GridLength.Auto});controls.RowDefinitions.Add(new(){Height=GridLength.Auto});
        var qualityGroup=new StackPanel{Margin=new Thickness(0,8,0,12)};
        var timeGroup=new StackPanel();
        var audioGroup=new StackPanel();
        if(!dashboard){qualityGroup.Children.Add(CreateQualityControls());controls.Children.Add(qualityGroup);}
        var durationHover=new CaptureSettingsHover(timeGroup);var durationPanel=Framed(durationHover);var audioPanel=Framed(audioGroup);
        Grid.SetRow(durationPanel,dashboard?0:1);controls.Children.Add(durationPanel);Grid.SetRow(audioPanel,dashboard?1:2);controls.Children.Add(audioPanel);
        timeGroup.Children.Add(Text("CLIP THE LAST",11));var time=Text(Duration(preferences.Seconds),20);time.FontWeight=FontWeights.SemiBold;timeGroup.Children.Add(time);
        var slider=new ReplaySlider{Seconds=preferences.Seconds};var presets=new System.Windows.Controls.Primitives.UniformGrid{Columns=5};var choices=new Dictionary<int,Button>();
        foreach(int seconds in new[]{30,60,120,180,300}){int n=seconds;var b=Button(Duration(n),()=>slider.Seconds=n);b.Padding=new Thickness(5,8,5,8);choices[n]=b;presets.Children.Add(b);}
        bool LengthLocked()=>armed||changing||engine.Active;
        void PaintTime(){time.Text=Duration(preferences.Seconds);foreach(var pair in choices){bool selected=pair.Key==preferences.Seconds;pair.Value.Background=pair.Value.BorderBrush=selected?ThemePalette.Accent:ThemePalette.Secondary;pair.Value.Foreground=selected?ThemePalette.OnAccent:ThemePalette.Foreground;pair.Value.Effect=null;}}
        timeGroup.Children.Add(slider);timeGroup.Children.Add(presets);
        bool refreshingLength=false;
        void UpdateLength()
        {
            bool locked=LengthLocked();
            refreshingLength=true;
            slider.Seconds=preferences.Seconds;
            refreshingLength=false;
            slider.IsEnabled=!locked;presets.IsEnabled=!locked;
            slider.Opacity=presets.Opacity=locked?.5:1;
            durationHover.SetLocked(locked);
            PaintTime();
        }
        slider.Changed+=value=>{
            if(refreshingLength)return;
            if(!LengthLocked()&&value!=preferences.Seconds){preferences.Seconds=value;SavePreferences();}
            UpdateStates();
        };
        stateUpdates[dashboard?"home-duration":"overlay-duration"]=UpdateLength;UpdateLength();
        audioGroup.Children.Add(Text("AUDIO SOURCES",11));audioGroup.Children.Add(AudioToggle("Desktop audio",true,dashboard));audioGroup.Children.Add(AudioToggle("Microphone",false,dashboard));
        audioGroup.Children.Add(Text("Input device",11));
        var input=new MicrophonePicker(()=>preferences.InputId,id=>{
            if(CanChangeCaptureSettings){preferences.InputId=id;SavePreferences();}
            return Task.CompletedTask;
        },!inspection);
        var inputLock=new CaptureSettingsHover(input,"Pause replay to change audio devices");
        void RefreshInput(){input.IsEnabled=CanChangeCaptureSettings;inputLock.SetLocked(!input.IsEnabled);}
        stateUpdates[dashboard?"home-audio-input":"overlay-audio-input"]=RefreshInput;
        RefreshInput();audioGroup.Children.Add(inputLock);
        if(dashboard)Grid.SetColumn(controls,1);columns.Children.Add(controls);
        if(dashboard){
            var summary=new Grid{Margin=new Thickness(0,4,20,0)};summary.RowDefinitions.Add(new());summary.RowDefinitions.Add(new(){Height=GridLength.Auto});summary.RowDefinitions.Add(new(){Height=GridLength.Auto});
            summary.Children.Add(new LiveCommandCanvas(engine,MuteLane,CreateQualityControls(),CaptureDisplayPicker(true)));
            var actions=new Grid();actions.ColumnDefinitions.Add(new());actions.ColumnDefinitions.Add(new(){Width=GridLength.Auto});var save=SaveButton();save.Height=42;actions.Children.Add(save);var pause=Button("",()=>_=ToggleReplayAsync());stateUpdates["home-pause"]=()=>SetPauseContent(pause);stateUpdates["home-pause"]();Grid.SetColumn(pause,1);actions.Children.Add(pause);Grid.SetRow(actions,1);summary.Children.Add(actions);
            var recent=new StackPanel{Margin=new Thickness(0,12,0,0)};recent.Children.Add(Text("Recent clips",16));recent.Children.Add(ClipsView(true,3));Grid.SetRow(recent,2);summary.Children.Add(recent);columns.Children.Add(summary);
        }
        Grid.SetRow(columns,1);root.Children.Add(columns);return root;
    }
    private async void MuteLane(string id,bool muted){try{if(id is "desktop" or "mic"){if(id=="desktop")preferences.Desktop=!muted;else preferences.Mic=!muted;SavePreferences();UpdateStates();await Task.Run(ApplyAudio);}else engine.MuteAudioLane(id,muted);}catch(Exception e){NotificationRequested?.Invoke(e.Message);}}
    private UIElement AudioToggle(string name,bool desktop,bool dashboard,string page="")
    {
        bool Current()=>desktop?preferences.Desktop:preferences.Mic;
        var state=Text(Current()?"Enabled":"Muted",10);state.Foreground=Muted;
        var row=new DockPanel{Margin=new Thickness(0,8,0,6)};var toggle=new CheckBox{IsChecked=Current(),VerticalAlignment=VerticalAlignment.Center};DockPanel.SetDock(toggle,Dock.Right);row.Children.Add(toggle);
        var icon=Button("",()=>{toggle.IsChecked=!toggle.IsChecked;Apply();});icon.Width=36;icon.Height=36;icon.Padding=new Thickness(9);
        icon.Content=new System.Windows.Shapes.Path{Data=Geometry.Parse(desktop?"M2,8 L6,8 L11,3 L11,21 L6,16 L2,16 Z M15,7 C20,10 20,14 15,17":"M8,5 C8,0 16,0 16,5 L16,12 C16,18 8,18 8,12 Z M4,11 L4,13 C4,23 20,23 20,13 L20,11 M12,22 L12,26"),Stroke=ThemePalette.Foreground,StrokeThickness=1.6,Stretch=Stretch.Uniform};
        row.Children.Add(icon);var text=new StackPanel{VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(7,0,0,0)};text.Children.Add(Text(name));text.Children.Add(state);row.Children.Add(text);
        async void Apply(){if(desktop)preferences.Desktop=toggle.IsChecked==true;else preferences.Mic=toggle.IsChecked==true;SavePreferences();state.Text=Current()?"Capturing":"Muted";try{await Task.Run(ApplyAudio);}catch(Exception e){state.Text="Unavailable";Log(e.Message);}}
        stateUpdates[(dashboard?"home-":"overlay-")+page+(desktop?"desktop":"microphone")]=()=>{toggle.IsChecked=Current();state.Text=Current()?"Enabled":"Muted";};toggle.Click+=(_,_)=>Apply();return row;
    }
    private static ImageSource LoadImage(string path){var image=new BitmapImage();image.BeginInit();image.CacheOption=BitmapCacheOption.OnLoad;image.UriSource=new Uri(path);image.EndInit();image.Freeze();return image;}
    private void OpenEditor(string path,bool trimming=true,bool dashboard=true)
    {
        if(quitting||editExports.ContainsKey(path))return;
        if(!dashboard||home?.IsVisible!=true||home.WindowState==WindowState.Minimized)
        {
            ShowHome();
            ShowHomeTab(TabFor(path));
        }

        clipViewer?.Close();
        bool recording=ClipCatalog.IsRecording(path);
        string[] clips=engine.Gallery.Where(clip=>clip.Recording==recording).Select(clip=>clip.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        int index=Array.FindIndex(clips,clip=>string.Equals(clip,path,StringComparison.OrdinalIgnoreCase));
        if(index<0)
        {
            clips=[path,..clips];
            index=0;
        }

        var ownerHandle=new WindowInteropHelper(home!).Handle;
        var bounds=System.Windows.Forms.Screen.FromHandle(ownerHandle).WorkingArea;
        var dpi=VisualTreeHelper.GetDpi(home!);
        double workWidth=bounds.Width/dpi.DpiScaleX,workHeight=bounds.Height/dpi.DpiScaleY;
        var viewer=new Window
        {
            Owner=home,Title="FLICK Clip Viewer",WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,
            ShowInTaskbar=false,Width=Math.Min(1600,workWidth*.92),Height=Math.Min(1000,workHeight*.91),
            WindowStartupLocation=WindowStartupLocation.CenterOwner,Background=ThemePalette.Surface,
            Foreground=ThemePalette.Foreground,FontFamily=FontFamily,FontSize=FontSize,Icon=Icon
        };
        viewer.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/FLICK;component/Theme.xaml",UriKind.Relative)});
        System.Windows.Shell.WindowChrome.SetWindowChrome(viewer,new System.Windows.Shell.WindowChrome{CaptionHeight=0,ResizeBorderThickness=new Thickness(0),GlassFrameThickness=new Thickness(0),CornerRadius=new CornerRadius(0)});
        viewer.SourceInitialized+=(_,_)=>OverlayWindow.Round(viewer);
        viewer.Loaded+=(_,_)=>OverlayWindow.KeepInWorkArea(viewer,bounds);
        viewer.Activated+=(_,_)=>{if(viewer.Content is ClipEditor editor&&!editor.IsKeyboardFocusWithin)editor.Focus();};
        viewer.Closed+=(_,_)=>{
            if(clipViewer==viewer){clipViewer=null;home!.IsEnabled=true;}
            (viewer.Content as ClipEditor)?.CloseForHide();
            viewer.Content=null;
        };
        Action? restoreFullscreen=null;
        void ToggleFullscreen()
        {
            if(restoreFullscreen is null)restoreFullscreen=OverlayWindow.EnterFullscreen(viewer);
            else{restoreFullscreen();restoreFullscreen=null;}
            (viewer.Content as ClipEditor)?.SetFullscreen(restoreFullscreen is not null);
        }

        void ShowClip(int current,bool edit,double volume,bool muted=false)
        {
            var previous=viewer.Content as ClipEditor;
            int next=current+1;
            while(next<clips.Length&&(!File.Exists(clips[next])||editExports.ContainsKey(clips[next])))next++;
            int prior=current-1;
            while(prior>=0&&(!File.Exists(clips[prior])||editExports.ContainsKey(clips[prior])))prior--;
            ClipEditor? editor=null;
            editor=new ClipEditor(clips[current],engine,CloseCurrent,
                (segments,size,overwrite,keep,error)=>QueueEditExport(clips[current],segments,size,overwrite,keep,error),edit,
                next<clips.Length?(level,isMuted)=>ShowClip(next,false,level,isMuted):null,volume,muted,
                prior>=0?(level,isMuted)=>ShowClip(prior,false,level,isMuted):null,ToggleFullscreen);
            editor.SetFullscreen(restoreFullscreen is not null);
            void CloseCurrent(){if(clipViewer==viewer&&ReferenceEquals(viewer.Content,editor))viewer.Close();}
            previous?.CloseForHide();
            viewer.Content=editor;
            FocusManager.SetFocusedElement(viewer,editor);
        }

        clipViewer=viewer;
        ShowClip(index,trimming,1);
        home!.IsEnabled=false;
        try{viewer.Show();viewer.Activate();}
        catch{home.IsEnabled=true;clipViewer=null;throw;}
    }
    private void RenameClip(string path,bool dashboard)
    {
        if(quitting||editExports.ContainsKey(path))return;
        if(!dashboard)
        {
            ShowHome();
            ShowHomeTab(TabFor(path));
        }
        if(home is null)return;

        var dialog=new Window
        {
            Owner=home,Title="Rename clip",Width=415,SizeToContent=SizeToContent.Height,
            WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,WindowStartupLocation=WindowStartupLocation.CenterOwner,
            ShowInTaskbar=false,Background=ThemePalette.Surface,Foreground=ThemePalette.Foreground,FontFamily=FontFamily,Icon=Icon
        };
        dialog.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/FLICK;component/Theme.xaml",UriKind.Relative)});
        var content=new StackPanel{Margin=new Thickness(18)};
        content.Children.Add(Text("Clip name",12));
        var input=new TextBox{Text=Path.GetFileNameWithoutExtension(path),MaxLength=255};
        System.Windows.Automation.AutomationProperties.SetName(input,"Clip name");
        content.Children.Add(input);
        var feedback=Text("",11);feedback.Foreground=Muted;content.Children.Add(feedback);
        var actions=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
        var cancel=new Button{Content="Cancel",IsCancel=true};
        var save=new Button{Content="Rename",IsDefault=true};
        actions.Children.Add(cancel);actions.Children.Add(save);content.Children.Add(actions);
        System.Windows.Shell.WindowChrome.SetWindowChrome(dialog,new System.Windows.Shell.WindowChrome{CaptionHeight=0,ResizeBorderThickness=new Thickness(0),GlassFrameThickness=new Thickness(0),CornerRadius=new CornerRadius(0)});
        dialog.SourceInitialized+=(_,_)=>OverlayWindow.Round(dialog);
        var body=new StackPanel();
        body.Children.Add(DialogHeader(dialog,"Rename clip"));
        body.Children.Add(content);
        dialog.Content=body;
        dialog.Loaded+=(_,_)=>{input.Focus();input.SelectAll();};

        bool busy=false;
        dialog.Closing+=(_,e)=>e.Cancel=busy;
        save.Click+=async(_,_)=>{
            busy=true;save.IsEnabled=cancel.IsEnabled=input.IsEnabled=false;
            feedback.Text="Renaming…";
            try{await ClipFiles.RenameAsync(path,input.Text);}
            catch(Exception e) when(e is IOException or UnauthorizedAccessException)
            {
                feedback.Text=e.Message;
                busy=false;save.IsEnabled=cancel.IsEnabled=input.IsEnabled=true;
                input.Focus();
                return;
            }
            busy=false;
            dialog.DialogResult=true;
        };
        if(dialog.ShowDialog()==true)_=engine.RefreshGalleryAsync();
    }
    // Shows FLICK's own timestamp names as a readable title. Renamed clips keep their name.
    internal static string ClipTitle(string path)
    {
        string name=Path.GetFileNameWithoutExtension(path);
        var match=System.Text.RegularExpressions.Regex.Match(name,@"\A(\d{4}-\d{2}-\d{2})_(\d{2})-(\d{2})-(\d{2})_[0-9a-f]{6}(_discord_[0-9a-f]{6})?\z");
        if(!match.Success)
        {
            var recording=System.Text.RegularExpressions.Regex.Match(name,@"\ARecording \d{4}-\d{2}-\d{2} (\d{2})-(\d{2})-(\d{2})( \(\d+\))?\z");
            return recording.Success?$"Recording {recording.Groups[1].Value}:{recording.Groups[2].Value}:{recording.Groups[3].Value}{recording.Groups[4].Value}":name;
        }
        return $"Replay {match.Groups[2].Value}:{match.Groups[3].Value}:{match.Groups[4].Value}"+(match.Groups[5].Success?" (Discord)":"");
    }
    private void QueueEditExport(string path,ClipFiles.EditSegment[] segments,ClipFiles.VideoSize? size,
        bool overwrite,int[] keep,string? error)
    {
        if(quitting||editExports.ContainsKey(path))return;
        editExportErrors.Remove(path);
        if(error is not null)editExportErrors[path]=error;
        else
        {
            var export=new EditExport(overwrite);
            editExports.Add(path,export);
            export.Completion=RunEditExportAsync(path,segments,size,keep,export);
        }
        exportVersion++;
        ShowHomeTab(TabFor(path));
        if(IsVisible&&tab=="Clips")ShowTab("Clips");
    }

    private async Task RunEditExportAsync(string path,ClipFiles.EditSegment[] segments,ClipFiles.VideoSize? size,
        int[] keep,EditExport export)
    {
        var progress=new Progress<string>(export.Report);
        CancellationToken cancellation=export.Cancellation.Token;
        try
        {
            // Let the closed viewer release its media handles before the worker starts.
            await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.ContextIdle);
            string output=await Task.Run(async()=>{
                if(export.Overwrite)await ClipFiles.WaitForFileReleaseAsync(path,TimeSpan.FromSeconds(8),cancellation);
                return await ClipFiles.SaveEditAsync(path,segments,size,export.Overwrite,progress,cancellation,keep);
            },cancellation);
            export.Complete(output);
            engine.ScheduleValidation(output);
            await engine.RefreshGalleryAsync();
        }
        catch(OperationCanceledException) when(cancellation.IsCancellationRequested)
        {
            // Cancelling is expected. The save worker removes any unfinished file.
        }
        catch(Exception e)
        {
            editExportErrors[path]=e is OperationCanceledException?"The edit export timed out.":e.Message;
        }
        finally
        {
            editExports.Remove(path);exportVersion++;
            export.Cancellation.Dispose();
            uiClipsChanged?.Invoke();
        }
    }

    private static void AddExportProgress(StackPanel tile,EditExport export)
    {
        var status=Text("",11);status.Foreground=Muted;status.TextWrapping=TextWrapping.Wrap;
        status.Margin=new Thickness(0,6,0,4);
        status.SetBinding(TextBlock.TextProperty,new System.Windows.Data.Binding(nameof(EditExport.Stage)){Source=export,Mode=System.Windows.Data.BindingMode.OneWay});
        System.Windows.Automation.AutomationProperties.SetLiveSetting(status,System.Windows.Automation.AutomationLiveSetting.Polite);
        var meter=new ProgressBar{Height=5,Minimum=0,Maximum=100,Foreground=Lime,Background=ThemePalette.Secondary};meter.SetResourceReference(StyleProperty,"AudioPeakMeter");
        System.Windows.Automation.AutomationProperties.SetName(meter,"Edit export progress");
        meter.SetBinding(ProgressBar.ValueProperty,new System.Windows.Data.Binding(nameof(EditExport.Percent)){Source=export,Mode=System.Windows.Data.BindingMode.OneWay});
        meter.SetBinding(ProgressBar.IsIndeterminateProperty,new System.Windows.Data.Binding(nameof(EditExport.Indeterminate)){Source=export,Mode=System.Windows.Data.BindingMode.OneWay});
        var cancel=Button("Cancel",export.Cancel);
        cancel.Padding=new Thickness(10,4,10,4);
        cancel.Margin=new Thickness(8,0,0,6);
        cancel.SetBinding(IsEnabledProperty,new System.Windows.Data.Binding(nameof(EditExport.CanCancel)){Source=export,Mode=System.Windows.Data.BindingMode.OneWay});
        System.Windows.Automation.AutomationProperties.SetName(cancel,"Cancel edit export");
        var row=new DockPanel{Margin=new Thickness(0,4,0,0)};
        DockPanel.SetDock(cancel,Dock.Right);
        row.Children.Add(cancel);
        row.Children.Add(status);
        tile.Children.Add(row);
        tile.Children.Add(meter);
    }

    private static TextBlock EditExportError(string error)
    {
        var failure=Text("Edit save failed: "+error,11);
        failure.Foreground=Brush("#F26972");
        failure.Margin=new Thickness(0,6,0,0);
        return failure;
    }

    // Unchanged clips keep their card when the list is rebuilt, so one new clip costs one new card.
    private enum ClipList {All,Recent,Recordings}
    private readonly Dictionary<(bool Dashboard,ClipList List,string Path),(ClipCard Entry,Border Card)> clipCards=new();
    private readonly Dictionary<(bool Dashboard,ClipList List),int> clipLists=new();
    private readonly Dictionary<(bool Dashboard,ClipList List),SmoothScrollViewer> clipScrolls=new();
    private const int CardsBeforeFirstPaint=9,CardsPerStep=6;
    private UIElement ClipsView(bool dashboard,int limit=60,bool recordings=false)
    {
        var recent=recordings?ClipList.Recordings:limit<=3?ClipList.Recent:ClipList.All;
        int build=clipLists[(dashboard,recent)]=clipLists.GetValueOrDefault((dashboard,recent))+1;
        var root=new StackPanel();
        var tiles=new System.Windows.Controls.Primitives.UniformGrid{Columns=!dashboard?1:recordings?2:3};
        int thumbnailHeight=limit==3?76:dashboard?140:150;
        var pendingOutputs=editExports.Values.Where(job=>!job.Overwrite&&job.Output is not null)
            .Select(job=>job.Output!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var entries=engine.Gallery.Where(clip=>clip.Recording==recordings&&!pendingOutputs.Contains(clip.Path)).Take(limit).ToArray();
        if(limit>3)
        {
            foreach(var error in editExportErrors.Where(item=>ClipCatalog.IsRecording(item.Key)==recordings))
                if(!entries.Any(clip=>StringComparer.OrdinalIgnoreCase.Equals(clip.Path,error.Key)))
                    root.Children.Add(EditExportError(Path.GetFileName(error.Key)+": "+error.Value));
            foreach(var pending in editExports.Where(job=>!job.Value.Overwrite&&ClipCatalog.IsRecording(job.Key)==recordings).Reverse())
            {
                var placeholder=new StackPanel();
                placeholder.Children.Add(new Border{Height=thumbnailHeight,Background=ThemePalette.Surface,
                    Child=new TextBlock{Text="New clip",Foreground=Muted,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center}});
                var name=Text(ClipTitle(pending.Key),11);
                name.TextTrimming=TextTrimming.CharacterEllipsis;
                placeholder.Children.Add(name);
                AddExportProgress(placeholder,pending.Value);
                tiles.Children.Add(Card(placeholder));
            }
        }
        var shown=entries.Select(clip=>clip.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach(var key in clipCards.Keys.Where(key=>key.Dashboard==dashboard&&key.List==recent&&!shown.Contains(key.Path)).ToArray())clipCards.Remove(key);
        void AddCard(ClipCard entry){
            string path=entry.Path;
            var cardKey=(dashboard,recent,path);
            bool plain=!editExports.ContainsKey(path)&&!editExportErrors.ContainsKey(path);
            if(plain&&clipCards.TryGetValue(cardKey,out var kept)&&kept.Entry==entry)
            {
                (kept.Card.Parent as Panel)?.Children.Remove(kept.Card);
                tiles.Children.Add(kept.Card);
                return;
            }
            editExports.TryGetValue(path,out var export);
            bool locked=export is not null;
            var tile=new StackPanel();
            if(entry.Thumbnail is not null)tile.Children.Add(new ClipThumbnail(entry.Thumbnail,thumbnailHeight,()=>OpenEditor(path,false,dashboard)){IsEnabled=!locked});
            else {tile.Children.Add(new Border{Height=thumbnailHeight,Background=Brush("#07080A"),Child=Text("Processing preview",11)});if(!locked)engine.RequestPreview(path);}
            var title=Text(ClipTitle(path),11);title.ToolTip=Path.GetFileName(path);title.TextWrapping=TextWrapping.NoWrap;title.TextTrimming=TextTrimming.CharacterEllipsis;title.Margin=new Thickness(0,8,0,2);tile.Children.Add(title);
            var tools=new DockPanel{IsEnabled=!locked};var buttons=new StackPanel{Orientation=Orientation.Horizontal};DockPanel.SetDock(buttons,Dock.Right);tools.Children.Add(buttons);
            buttons.Children.Add(IconButton("M5,2 L13,2 M9,2 L9,16 M5,16 L13,16","Rename clip",Muted,()=>RenameClip(path,dashboard)));
            buttons.Children.Add(IconButton("M2,14 L3,10 L12,1 L16,5 L7,14 Z M10,3 L14,7","Edit Video",Muted,()=>OpenEditor(path,true,dashboard)));
            buttons.Children.Add(IconButton("M4,4 C7,2 15,2 18,4 L21,16 L16,19 L14,16 M8,16 L6,19 L1,16 Z M7,10 A1,1 0 1 0 9,10 A1,1 0 1 0 7,10 M13,10 A1,1 0 1 0 15,10 A1,1 0 1 0 13,10","Send to Discord",Muted,()=>ShowDiscordShare(path,false,dashboard)));
            var trash=IconButton("M2,4 L16,4 M6,4 L6,1 L12,1 L12,4 M4,5 L5,17 L13,17 L14,5 M7,7 L7,14 M11,7 L11,14","Delete clip",Muted,()=>{});buttons.Children.Add(trash);
            var date=Text(entry.Created.ToString(limit==3?"dd MMM":"dd MMM yyyy  HH:mm")+(limit==3?"":$"  ·  {Math.Max(1,entry.Size/1_000_000d):0} MB"),10);date.Foreground=Muted;date.VerticalAlignment=VerticalAlignment.Center;tools.Children.Add(date);tile.Children.Add(tools);
            if(limit>3&&export?.Overwrite==true)AddExportProgress(tile,export);
            if(limit>3&&editExportErrors.TryGetValue(path,out string? error))tile.Children.Add(EditExportError(error));
            var card=Card(tile);tiles.Children.Add(card);
            if(plain&&entry.Thumbnail is not null)clipCards[cardKey]=(entry,card);else clipCards.Remove(cardKey);
            // Deleting is permanent, so the first click only asks.
            string dateText=date.Text;bool confirming=false;
            void Confirm(bool value){confirming=value;date.Text=value?(limit==3?"Delete?":"Click again to delete"):dateText;date.Foreground=value?Brush("#F26972"):Muted;}
            card.MouseLeave+=(_,_)=>{if(confirming)Confirm(false);};
            trash.LostKeyboardFocus+=(_,_)=>{if(confirming)Confirm(false);};
            trash.Click+=async(_,_)=>{if(quitting||editExports.ContainsKey(path))return;if(!confirming){Confirm(true);return;}Confirm(false);card.IsEnabled=false;card.Opacity=0.35;try{await ClipFiles.DeleteAsync(path);tiles.Children.Remove(card);await engine.RefreshGalleryAsync();}catch(Exception e){card.IsEnabled=true;card.Opacity=1;date.Text="Delete failed";date.ToolTip=e.Message;}};
        }
        // Draw what fits on screen first and add the rest while the page is already usable.
        int next=0,fresh=0;
        void AddUntil(int budget)
        {
            for(fresh=0;next<entries.Length&&fresh<budget;next++)
            {
                if(!clipCards.TryGetValue((dashboard,recent,entries[next].Path),out var kept)||kept.Entry!=entries[next])fresh++;
                AddCard(entries[next]);
            }
        }
        void AddRest()
        {
            if(quitting||next>=entries.Length||clipLists[(dashboard,recent)]!=build)return;
            AddUntil(CardsPerStep);
            Dispatcher.BeginInvoke(DispatcherPriority.Background,AddRest);
        }
        AddUntil(CardsBeforeFirstPaint);
        if(next<entries.Length)Dispatcher.BeginInvoke(DispatcherPriority.Background,AddRest);
        if(tiles.Children.Count==0)root.Children.Add(Text(recordings?$"No recordings yet. Press {preferences.RecordShortcut} or Start recording.":$"No clips yet. Press {preferences.SaveShortcut} to save the last {Duration(preferences.Seconds)}.",12));else root.Children.Add(tiles);
        if(limit<=3)return root;
        var page=new Grid();page.RowDefinitions.Add(new(){Height=GridLength.Auto});page.RowDefinitions.Add(new());page.RowDefinitions.Add(new(){Height=GridLength.Auto});
        var gallery=new SmoothScrollViewer{Content=root,VerticalScrollBarVisibility=ScrollBarVisibility.Hidden,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};Grid.SetRow(gallery,1);page.Children.Add(gallery);
        // Keep the scroll position when the list changes.
        if(clipScrolls.TryGetValue((dashboard,recent),out var before)&&before.VerticalOffset>0)
        {
            double offset=before.VerticalOffset;
            RoutedEventHandler? restore=null;
            restore=(_,_)=>{gallery.Loaded-=restore;gallery.ScrollToVerticalOffset(offset);};
            gallery.Loaded+=restore;
        }
        clipScrolls[(dashboard,recent)]=gallery;
        if(recordings){page.Children.Remove(gallery);return gallery;}
        var footer=new StackPanel{Margin=new Thickness(0,14,0,0)};footer.Children.Add(new Border{Height=1,Background=ThemePalette.Divider,Margin=new Thickness(0,0,0,12)});var actions=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Center};actions.Children.Add(Button("Open Clips Folder",()=>OpenFolder()));var transcode=Button("Send a video to Discord",ImportExternalVideo);transcode.SetResourceReference(StyleProperty,"DiscordButton");actions.Children.Add(transcode);footer.Children.Add(actions);Grid.SetRow(footer,2);page.Children.Add(footer);return page;
    }
    private UIElement SettingsView(bool dashboard)
    {
        var root=new Grid{Margin=new Thickness(0,10,0,0)};
        root.ColumnDefinitions.Add(new(){Width=new GridLength(148)});
        root.ColumnDefinitions.Add(new());
        var navigation=new StackPanel{Margin=new Thickness(0,0,12,0)};
        var navigationScroll=new SmoothScrollViewer{Content=navigation,VerticalScrollBarVisibility=ScrollBarVisibility.Hidden,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        root.Children.Add(new Border{Child=navigationScroll,BorderBrush=ThemePalette.Divider,BorderThickness=new Thickness(0,0,1,0)});
        var content=new ContentControl{Margin=new Thickness(20,0,0,0),HorizontalContentAlignment=HorizontalAlignment.Stretch,VerticalContentAlignment=VerticalAlignment.Stretch};
        Grid.SetColumn(content,1);
        root.Children.Add(content);
        var items=new List<(string Name,Button Button,SmoothScrollViewer View)>();
        void Select(string name)
        {
            if(dashboard)homeSettingsSection=name;else overlaySettingsSection=name;
            foreach(var item in items)
            {
                bool selected=item.Name==name;
                item.Button.Background=selected?ThemePalette.Secondary:Brushes.Transparent;
                item.Button.BorderBrush=Brushes.Transparent;
                item.Button.Foreground=selected?ThemePalette.Foreground:Muted;
                if(selected)content.Content=item.View;
            }
        }
        StackPanel Section(string name)
        {
            var panel=new StackPanel{Width=dashboard?640:double.NaN,HorizontalAlignment=dashboard?HorizontalAlignment.Left:HorizontalAlignment.Stretch,Margin=new Thickness(0,0,8,12)};
            var heading=Text(name,20);
            heading.FontWeight=FontWeights.SemiBold;
            heading.Margin=new Thickness(0,2,0,14);
            panel.Children.Add(heading);
            var entry=Button(name,()=>Select(name));
            entry.HorizontalContentAlignment=HorizontalAlignment.Left;
            entry.Padding=new Thickness(10,6,8,6);
            entry.Margin=new Thickness(0,0,0,5);
            if(name=="About")
            {
                var label=new StackPanel{Orientation=Orientation.Horizontal};
                var icon=new System.Windows.Shapes.Path{Data=Geometry.Parse("M8,1 A7,7 0 1 0 8,15 A7,7 0 1 0 8,1 M8,7 L8,12 M8,4 L8,5"),Width=15,Height=15,Stretch=Stretch.Uniform,StrokeThickness=1.4,Margin=new Thickness(0,0,7,0),VerticalAlignment=VerticalAlignment.Center};
                icon.SetBinding(System.Windows.Shapes.Shape.StrokeProperty,new System.Windows.Data.Binding(nameof(Foreground)){Source=entry});
                label.Children.Add(icon);
                label.Children.Add(new TextBlock{Text=name,VerticalAlignment=VerticalAlignment.Center});
                entry.Content=label;
                System.Windows.Automation.AutomationProperties.SetName(entry,name);
            }
            navigation.Children.Add(entry);
            var view=new SmoothScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Hidden,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
            items.Add((name,entry,view));
            return panel;
        }
        CheckBox Toggle(Panel host,string label,bool initial,Action<bool> change){var toggle=new CheckBox{IsChecked=initial};var row=new DockPanel{Margin=new Thickness(0,8,0,14)};DockPanel.SetDock(toggle,Dock.Right);row.Children.Add(toggle);row.Children.Add(Text(label));toggle.Click+=(_,_)=>{change(toggle.IsChecked==true);SavePreferences();ViewSettingsChanged?.Invoke();};host.Children.Add(row);return toggle;}
        var general=Section("General");
        Toggle(general,"Launch on startup",preferences.LaunchOnLogin,value=>{preferences.LaunchOnLogin=value;if(!inspection)try{preferences.ApplyStartup();}catch(Exception e){Log(e.Message);}});
        var autoResume=Toggle(general,"Auto-resume replay after 2 minutes",preferences.AutoResumeReplay,value=>{
            preferences.AutoResumeReplay=value;
            UpdateAutoResumeTimer();
            UpdateStates();
        });
        autoResume.ToolTip="Automatically resume replay after it has been paused for two minutes.";
        stateUpdates[dashboard?"home-auto-resume":"overlay-auto-resume"]=()=>autoResume.IsChecked=preferences.AutoResumeReplay;
        AddCaptureBackendSetting(Section("Capture"),dashboard);
        var audioSection=Section("Audio");
        var audio=Button("Audio lanes",()=>{
            if(!CanChangeCaptureSettings)return;
            var selector=new AudioSourceSelector(preferences.AudioSources,selected=>{
                if(!CanChangeCaptureSettings)throw new InvalidOperationException("Pause replay to change audio devices.");
                preferences.AudioSources=selected.ToList();
                SavePreferences();UpdateStates();
            },!inspection){Owner=Window.GetWindow(root)};
            autoResumeTimer.Stop();
            try{selector.ShowDialog();}
            finally{UpdateAutoResumeTimer();}
        });
        audio.HorizontalAlignment=HorizontalAlignment.Left;
        var audioLock=new CaptureSettingsHover(audio,"Pause replay to change audio devices"){HorizontalAlignment=HorizontalAlignment.Left,MinWidth=230};
        void RefreshAudio()
        {
            audio.Content="Audio lanes · "+preferences.AudioSources.Sum(s=>s.LaneCount)+" additional";
            audio.IsEnabled=CanChangeCaptureSettings;
            audioLock.SetLocked(!audio.IsEnabled);
        }
        stateUpdates[dashboard?"home-audio-lanes":"overlay-audio-lanes"]=RefreshAudio;
        RefreshAudio();audioSection.Children.Add(audioLock);
        var storageSection=Section("Storage");
        storageSection.Children.Add(Text("Storage Location",11));var storage=new DockPanel{Margin=new Thickness(0,2,0,16)};var path=Text(StorageLocations.Current,11);path.TextWrapping=TextWrapping.NoWrap;path.TextTrimming=TextTrimming.CharacterEllipsis;path.ToolTip=StorageLocations.Current;path.VerticalAlignment=VerticalAlignment.Center;var browse=Button("Browse",()=>{});DockPanel.SetDock(browse,Dock.Right);storage.Children.Add(browse);storage.Children.Add(new Border{Padding=new Thickness(8),Background=ThemePalette.Secondary,CornerRadius=new CornerRadius(6),Child=path});storageSection.Children.Add(storage);
        var meter=new ClipStorageMeter(engine);storageSection.Children.Add(meter);
        browse.Click+=async(_,_)=>{using var picker=new System.Windows.Forms.FolderBrowserDialog{InitialDirectory=StorageLocations.Current,SelectedPath=StorageLocations.Current,UseDescriptionForTitle=true,Description="Choose a local FLICK clips folder"};if(picker.ShowDialog(new DialogOwner(new WindowInteropHelper(Window.GetWindow(browse)).Handle))!=System.Windows.Forms.DialogResult.OK)return;browse.IsEnabled=false;try{await Task.Run(()=>StorageLocations.Set(picker.SelectedPath));preferences.StoragePath=StorageLocations.Current;path.Text=StorageLocations.Current;path.ToolTip=path.Text;SavePreferences();meter.Refresh();await engine.RefreshGalleryAsync();}catch(Exception e){NotificationRequested?.Invoke(e.Message);}finally{browse.IsEnabled=true;}};
        var hud=Section("HUD");
        Toggle(hud,"Show replay & microphone HUD",preferences.HudEnabled,value=>preferences.HudEnabled=value);
        hud.Children.Add(Text("HUD Indicator Position",11));var corner=new ComboBox{ItemsSource=new[]{"Top-Right","Top-Left","Bottom-Right","Bottom-Left"},SelectedItem=preferences.HudPosition};corner.SelectionChanged+=(_,_)=>{preferences.HudPosition=(string)corner.SelectedItem;SavePreferences();ViewSettingsChanged?.Invoke();};hud.Children.Add(corner);
        var appearance=Section("Appearance");
        appearance.Children.Add(Text("Accent color (#RRGGBB)",11));var hex=new TextBox{Text=preferences.AccentHex,MaxLength=7,MinHeight=35};hex.TextChanged+=(_,_)=>{string color=hex.Text.Trim();if(color.Length==0)color=ThemePalette.DefaultAccent;if(!ThemePalette.ValidHex(color)){hex.ToolTip="Use # followed by six hexadecimal digits.";return;}preferences.AccentHex=color;ThemePalette.Apply(color,preferences.ThemeVariant);SavePreferences();};appearance.Children.Add(hex);
        appearance.Children.Add(Text("Theme",11));var theme=new ComboBox{ItemsSource=ThemePalette.Variants,SelectedItem=preferences.ThemeVariant};theme.SelectionChanged+=(_,_)=>{preferences.ThemeVariant=(string)theme.SelectedItem;ThemePalette.Apply(preferences.AccentHex,preferences.ThemeVariant);SavePreferences();};appearance.Children.Add(theme);
        var shortcuts=Section("Shortcuts");
        shortcuts.Children.Add(Text("Open overlay shortcut",11));shortcuts.Children.Add(ShortcutInput(0));
        shortcuts.Children.Add(Text("FLICK It shortcut",11));shortcuts.Children.Add(ShortcutInput(1));
        shortcuts.Children.Add(Glyph.WithHelp(Text("Quick clip shortcut",11),"Saves only the last few moments, without changing your main clip length."));
        var quickRow=new Grid();quickRow.ColumnDefinitions.Add(new());quickRow.ColumnDefinitions.Add(new(){Width=new GridLength(170)});
        quickRow.Children.Add(ShortcutInput(3));
        int[] quickLengths=new[]{0,15,30,60,120}.Append(preferences.QuickSeconds).Distinct().Order().ToArray();
        var quickLength=new ComboBox{ItemsSource=quickLengths.Select(n=>n==0?"Off":"Last "+Duration(n)).ToArray(),SelectedIndex=Array.IndexOf(quickLengths,preferences.QuickSeconds),Margin=new Thickness(8,0,0,0)};
        System.Windows.Automation.AutomationProperties.SetName(quickLength,"Quick clip length");
        quickLength.SelectionChanged+=(_,_)=>{if(quickLength.SelectedIndex<0)return;preferences.QuickSeconds=quickLengths[quickLength.SelectedIndex];ShortcutApplyRequested?.Invoke(Shortcuts);SavePreferences();};
        Grid.SetColumn(quickLength,1);quickRow.Children.Add(quickLength);shortcuts.Children.Add(quickRow);
        shortcuts.Children.Add(Glyph.WithHelp(Text("Screenshot shortcut",11),"Saves a picture of the screen FLICK is recording."));shortcuts.Children.Add(ShortcutInput(2));
        shortcuts.Children.Add(Glyph.WithHelp(Text("Record screen shortcut",11),"Starts a normal screen recording. Press it again to stop."));shortcuts.Children.Add(ShortcutInput(4));
        var about=Section("About");
        void AddLink(string label,string url)
        {
            var link=Button(label,()=>{
                try{Process.Start(new ProcessStartInfo(url){UseShellExecute=true});}
                catch(Win32Exception){NotificationRequested?.Invoke("Windows could not open the default browser.");}
            });
            link.ToolTip=url;
            link.HorizontalAlignment=HorizontalAlignment.Left;
            about.Children.Add(link);
        }
        AddLink("Portfolio","https://zaidalmousawi.com/");
        AddLink("GitHub","https://github.com/ZeeEmn");
        Select(dashboard?homeSettingsSection:overlaySettingsSection);
        return root;
    }
    private void DisplaySettingsChanged(object? sender,EventArgs e)
    {
        if(Dispatcher.HasShutdownStarted)return;
        Dispatcher.BeginInvoke(DispatcherPriority.Background,()=>{
            if(quitting)return;
            displayOptions=null;
            UpdateStates();
        });
    }

    private UIElement CaptureDisplayPicker(bool dashboard,bool recording=false)
    {
        bool CanChange()=>recording?CanChangeRecordSettings:CanChangeCaptureSettings;
        bool Running()=>recording?recorder.Active:engine.Active;
        var row=new DockPanel{Margin=new Thickness(dashboard&&!recording?45:0,5,0,8),LastChildFill=false};
        var caption=Text(recording?"Display to record:":"Currently Capturing:",11);
        caption.Foreground=Muted;
        caption.VerticalAlignment=VerticalAlignment.Center;
        caption.Margin=new Thickness(0,0,8,0);
        row.Children.Add(caption);
        var selector=new ComboBox{DisplayMemberPath=nameof(DxgiDisplays.Option.Label),MaxWidth=260,MinWidth=100};
        System.Windows.Automation.AutomationProperties.SetName(selector,recording?"Display to record":"Capture display");
        row.Children.Add(selector);
        bool refreshing=false;
        void Refresh()
        {
            refreshing=true;
            var options=displayOptions??=DxgiDisplays.Options();
            if(!ReferenceEquals(selector.ItemsSource,options))selector.ItemsSource=options;
            selector.SelectedItem=Running()
                ?options.FirstOrDefault(option=>string.Equals(option.DeviceName,recording?recorder.ActiveDisplayName:engine.ActiveDisplayName,StringComparison.OrdinalIgnoreCase))
                :DxgiDisplays.Choose(options,recording?preferences.RecordDisplay:preferences.CaptureDisplay);
            selector.IsEnabled=CanChange()&&options.Length>0;
            selector.ToolTip=recording?"Choose the display to record.":selector.IsEnabled?"Choose the display to capture on resume.":"Pause replay to change the capture display.";
            if(!selector.IsEnabled)selector.IsDropDownOpen=false;
            refreshing=false;
        }
        selector.SelectionChanged+=(_,_)=>{
            if(refreshing)return;
            if(CanChange()&&selector.SelectedItem is DxgiDisplays.Option selected)
            {
                string? id=selected.Primary?null:selected.Id;
                if(recording)preferences.RecordDisplay=id;else preferences.CaptureDisplay=id;
                SavePreferences();
            }
            Refresh();
        };
        stateUpdates[(dashboard?"home-":"overlay-")+(recording?"record-":"")+"display"]=Refresh;
        Refresh();
        return row;
    }

    private void AddCaptureBackendSetting(Panel panel,bool dashboard)
    {
        panel.Children.Add(Text("Capture backend",11));
        var backends=new[]{(Id:WgcCapture.Dxgi,Label:"DXGI Desktop Duplication"),(Id:WgcCapture.Beta,Label:WgcCapture.Beta)};
        var selector=new ComboBox{ItemsSource=backends.Select(backend=>backend.Label).ToArray()};
        var hint=Text("",11);hint.Foreground=Muted;
        bool refreshing=false;
        void Refresh(){
            refreshing=true;
            selector.SelectedIndex=preferences.CaptureBackend==WgcCapture.Beta?1:0;
            selector.IsEnabled=CanChangeCaptureSettings;
            if(!selector.IsEnabled)selector.IsDropDownOpen=false;
            hint.Text=CanChangeCaptureSettings?"Applies on resume. Windows may show a capture border in Beta."
                :engine.Active?$"Active: {engine.ActiveBackendLabel}. Pause replay to change."
                :"Pause replay to change capture settings.";
            refreshing=false;
        }
        selector.SelectionChanged+=(_,_)=>{
            if(refreshing)return;
            if(!CanChangeCaptureSettings||selector.SelectedIndex<0){Refresh();return;}
            preferences.CaptureBackend=backends[selector.SelectedIndex].Id;
            wgcFallback=false;
            SavePreferences();
            UpdateStates();
        };
        panel.Children.Add(selector);
        panel.Children.Add(hint);
        stateUpdates[dashboard?"home-backend":"overlay-backend"]=Refresh;
        Refresh();
    }
    internal bool CanChangeCaptureSettings=>!armed&&!changing&&!engine.Active&&!recorder.Active&&!quitting;
    private QualityControls CreateQualityControls(){qualityControls.RemoveAll(w=>!w.TryGetTarget(out _));var controls=new QualityControls(preferences,()=>CanChangeCaptureSettings,ApplyQualityAsync);qualityControls.Add(new(controls));return controls;}
    private Task ApplyQualityAsync(){if(CanChangeCaptureSettings)SavePreferences();UpdateStates();return Task.CompletedTask;}
    private sealed class DialogOwner(IntPtr handle):System.Windows.Forms.IWin32Window{public IntPtr Handle=>handle;}
    private static Button PatchNotesButton()
    {
        var button=Button("Patch Notes",PatchNotes.Open);
        button.FontSize=11;
        button.Foreground=Muted;
        button.Background=Brushes.Transparent;
        button.BorderThickness=new Thickness(0);
        button.Padding=new Thickness(8,6,8,6);
        button.Margin=new Thickness(4,0,4,8);
        button.IsEnabled=PatchNotes.HasNotes;
        DockPanel.SetDock(button,Dock.Right);
        return button;
    }

    private static TextBlock VersionLabel()
    {
        var version=Text("FLICK v"+UpdateChecker.DisplayVersion,11);
        version.Foreground=Muted;
        version.VerticalAlignment=VerticalAlignment.Center;
        version.Margin=new Thickness(8,0,8,8);
        DockPanel.SetDock(version,Dock.Right);
        return version;
    }
    private Button FeedbackButton(){var link=Button("Report Bug / Give Feedback",()=>{try{FeedbackLink.Open();}catch(Exception e){NotificationRequested?.Invoke(e.Message);}});link.Foreground=Muted;link.Background=Brushes.Transparent;link.BorderThickness=new Thickness(0);link.FontSize=10;link.Padding=new Thickness(8,6,8,6);link.Margin=new Thickness(0,0,22,8);link.HorizontalAlignment=HorizontalAlignment.Right;return link;}
    private Button UpdateButton(){var button=Button("",()=>_=CheckForUpdatesAsync(true));button.Background=Brushes.Transparent;button.BorderThickness=new Thickness(0);button.Padding=new Thickness(8,6,8,6);button.Margin=new Thickness(20,0,0,8);button.HorizontalAlignment=HorizontalAlignment.Left;button.FontSize=11;updateButtons.Add(new(button));RefreshUpdateButtons();return button;}
    private void RefreshUpdateButtons(){for(int i=updateButtons.Count-1;i>=0;i--){if(!updateButtons[i].TryGetTarget(out var button)){updateButtons.RemoveAt(i);continue;}var row=new StackPanel{Orientation=Orientation.Horizontal};row.Children.Add(new System.Windows.Shapes.Path{Data=Geometry.Parse("M12,3 A6,6 0 1 0 14,10 M12,0 L12,4 L8,4"),Stroke=Muted,StrokeThickness=1.5,Width=15,Height=15,Stretch=Stretch.Uniform,Margin=new Thickness(0,0,7,0)});row.Children.Add(Text(updateBusy?"Checking for updates…":updateResult?.State==UpdateState.Available?"Update available":"Check for updates",11));if(updateResult?.State==UpdateState.Available&&!updateBusy){button.Background=ThemePalette.Accent;foreach(var part in row.Children){if(part is TextBlock words){words.Foreground=ThemePalette.OnAccent;words.FontWeight=FontWeights.Bold;}else if(part is System.Windows.Shapes.Shape icon)icon.Stroke=ThemePalette.OnAccent;}}else button.Background=Brushes.Transparent;button.Content=row;button.IsEnabled=!updateBusy;button.ToolTip=updateResult?.Message??"Check GitHub for a FLICK update.";}}
    public async Task CheckForUpdatesAsync(bool manual=false){
        if(inspection||quitting)return;
        if(manual&&updateWindow is {IsVisible:true}){updateWindow.Activate();return;}
        if(manual&&updateResult is { State:UpdateState.Available,Installer:not null } available){ShowUpdateWindow(available);return;}
        if(updateBusy)return;updateBusy=true;RefreshUpdateButtons();
        try{var result=await UpdateChecker.CheckAsync(updateLifetime.Token);if(quitting)return;updateResult=result;
            if(manual)ShowUpdateWindow(result);
        }finally{updateBusy=false;if(!quitting)RefreshUpdateButtons();}
    }
    // One small request to GitHub now and every 30 minutes. It runs off the interface thread, gives up after four
    // seconds, never overlaps itself, and says nothing unless there is an update.
    internal void StartUpdateChecks()
    {
        if(inspection||quitting||updateTimer.IsEnabled)return;
        updateTimer.Tick+=(_,_)=>_=CheckQuietlyAsync();
        updateTimer.Start();
        _=CheckQuietlyAsync();
    }
    private async Task CheckQuietlyAsync()
    {
        if(quitting||quietCheck||updateBusy||UpdateInstalling||updateWindow is not null)return;
        quietCheck=true;
        try
        {
            var result=await findUpdate(updateLifetime.Token);
            // A failed check, such as being offline, must not hide an update that was already found.
            if(quitting||updateBusy||updateWindow is not null||result.State==UpdateState.Unavailable)return;
            bool changed=updateResult?.State!=result.State||updateResult?.Tag!=result.Tag;
            updateResult=result;
            if(changed)RefreshUpdateButtons();
            if(result.State==UpdateState.Available)UpdateFound?.Invoke(result.Message+" Click here to update.");
        }
        catch(Exception e){Log("Update check: "+e.Message);}
        finally{quietCheck=false;}
    }
    internal void OpenFoundUpdate(){if(updateResult is {State:UpdateState.Available} found)ShowUpdateWindow(found);else ShowHome();}
    internal void ShowUpdateWindow(UpdateResult result)
    {
        if(quitting)return;
        if(updateWindow is {IsVisible:true}){updateWindow.Activate();return;}
        try
        {
            if(home?.IsVisible!=true||home.WindowState==WindowState.Minimized)ShowHome();
            if(home is not {IsVisible:true} owner)throw new InvalidOperationException("FLICK Home is unavailable.");
            var window=new UpdateWindow(owner,result,InstallUpdateAsync,()=>Dispatcher.BeginInvoke(exit));
            updateWindow=window;
            window.Closed+=(_,_)=>updateWindow=null;
            window.Show();
        }
        catch(Exception e) when(e is InvalidOperationException or IOException or System.Windows.Markup.XamlParseException)
        {
            updateWindow=null;updateResult=null;RefreshUpdateButtons();
            PrivateLog.Write("updates.log",$"Update window failed (0x{e.HResult:X8}).");
            NotificationRequested?.Invoke("Could not open the update window. Try Check for updates again.");
        }
    }

    private async Task InstallUpdateAsync(string path,UpdateAsset installer)
    {
        if(recorder.Active)throw new InvalidOperationException("Stop the recording before installing.");
        if(changing||quitting||clipViewer is not null)
            throw new InvalidOperationException("Finish any capture changes and close the clip viewer before installing.");
        UpdateInstalling=true;
        bool wasArmed=armed;
        quitting=true;armed=false;autoTimer.Stop();autoResumeTimer.Stop();UpdateSaveButtons();
        try
        {
            if(startupTask is not null)await startupTask.WaitAsync(TimeSpan.FromSeconds(20));
            if(pendingReplaySave is not null)await pendingReplaySave.Task.WaitAsync(TimeSpan.FromSeconds(120));
            await engine.FinishPendingSaveAsync();
            await recorder.FinishSavesAsync();
            await Task.WhenAll(editExports.Values.Select(export=>export.Completion));
            await engine.FinishValidationAsync().WaitAsync(TimeSpan.FromSeconds(45));
            preferenceTimer.Stop();
            await Task.Run(preferences.Save);
            await engine.StopAsync();
            UpdateInstaller.Start(path,installer,preferences.LaunchOnLogin);
        }
        catch
        {
            quitting=false;armed=wasArmed;UpdateInstalling=false;
            autoTimer.Start();UpdateAutoResumeTimer();UpdateStates();
            throw;
        }
    }

    private void ImportExternalVideo(){var picker=new Microsoft.Win32.OpenFileDialog{Title="Choose a video to send",Filter="Video files|*.mp4;*.m4v;*.mov;*.mkv;*.webm;*.avi;*.wmv;*.mpg;*.mpeg;*.ts;*.flv;*.ogv|All files|*.*",CheckFileExists=true,Multiselect=false};Window owner=home?.IsVisible==true?home:this;if(picker.ShowDialog(owner)==true)try{string path=ReadOnlyVideo.LocalFile(picker.FileName);ShowDiscordShare(path,true,owner==home);}catch(Exception e){NotificationRequested?.Invoke(e.Message);}}
    // A real window, because typing does not work reliably in the in-game panel. Same approach as renaming a clip.
    private void ShowDiscordShare(string path,bool external,bool dashboard)
    {
        if(quitting||editExports.ContainsKey(path))return;
        if(!dashboard||home?.IsVisible!=true){ShowHome();ShowHomeTab(external?"Clips":TabFor(path));}
        if(home is not null)new DiscordShareWindow(home,path,external).ShowDialog();
    }
    private TextBox ShortcutInput(int kind){
        var box=new ShortcutField(()=>AllShortcuts[kind],async value=>{
            string[] old=AllShortcuts,changed=AllShortcuts;changed[kind]=value;
            if(changed.Select(Shortcut.Parse).Distinct().Count()!=ShortcutCount)throw new InvalidOperationException("Shortcuts must be different.");
            void Store(string[] keys){preferences.PanelShortcut=keys[0];preferences.SaveShortcut=keys[1];preferences.ScreenshotShortcut=keys[2];preferences.QuickShortcut=keys[3];preferences.RecordShortcut=keys[4];}
            Store(changed);
            // Only the edited shortcut has to be free, so one that is already taken does not block changing the others.
            if(ShortcutApplyRequested?.Invoke(Shortcuts) is {} accepted&&!accepted[kind]){Store(old);ShortcutApplyRequested?.Invoke(Shortcuts);return false;}
            try{if(!inspection)await Task.Run(preferences.Save);ShortcutsChanged?.Invoke(PanelShortcut,SaveShortcut);UpdateStates();return true;}
            catch{Store(old);ShortcutApplyRequested?.Invoke(Shortcuts);throw;}
        },(field,active)=>{
            if(active){if(listeningField!=field)listeningField?.CancelCapture();listeningField=field;ShortcutCaptureStateChanged?.Invoke(true);if(Window.GetWindow(field)==this){OverlayWindow.SetMouseOnly(this,false);Activate();}}
            else if(listeningField==field){listeningField=null;ShortcutCaptureStateChanged?.Invoke(false);OverlayWindow.SetMouseOnly(this,true);}
        });shortcutFields.Add(new(box));return box;
    }
    internal async Task SaveScreenshotAsync()
    {
        if(quitting)return;
        try
        {
            string? display=recorder.Active?recorder.ActiveDisplayName:engine.Active?engine.ActiveDisplayName:
                preferences.CaptureDisplay is null?null:DxgiDisplays.Choose(DxgiDisplays.Options(),preferences.CaptureDisplay)?.DeviceName;
            string path=await ScreenshotCapture.SaveAsync(display);
            engine.NotifyClipsChanged();
            SavedClipNotification?.Invoke(path);
            NotificationRequested?.Invoke("Screenshot saved: "+Path.GetFileName(path));
        }
        catch(Exception e){NotificationRequested?.Invoke(e.Message);}
    }
    private void SavePreferences(){settingsVersion++;if(!inspection){preferenceTimer.Stop();preferenceTimer.Start();}}
    private static string Duration(int seconds)=>seconds<60?$"{seconds}s":seconds%60==0?$"{seconds/60}m":$"{seconds/60}m {seconds%60}s";
    private void UpdateAutoResumeTimer()
    {
        autoResumeTimer.Stop();
        if(preferences.AutoResumeReplay&&CanChangeCaptureSettings)autoResumeTimer.Start();
    }
    private async Task ToggleReplayAsync()
    {
        if(changing||quitting)return;
        if(recorder.Active){NotificationRequested?.Invoke("Stop the recording first. Instant replay comes back by itself.");return;}
        autoResumeTimer.Stop();
        armed=!armed;
        if(armed){
            wgcFallback=false;
            engine.RetryNow();
            await EnsureReplayAsync();
        }else{
            notifyAutoResume=false;
            changing=true;
            UpdateStates();
            try{await engine.FinishPendingSaveAsync();await engine.StopAsync();}
            catch(Exception e){armed=engine.Active;NotificationRequested?.Invoke(e.Message);}
            finally{changing=false;UpdateAutoResumeTimer();UpdateStates();}
        }
    }
    internal bool CanSaveReplay=>armed&&!changing&&engine.Active&&!quitting;
    // Rebuilt only when the state flips, because this runs on every status refresh.
    private void SetPauseContent(Button button)
    {
        button.IsEnabled=!recorder.Active;
        string text=armed?"Pause":"Resume";
        if(Equals(button.Tag,text))return;
        button.Tag=text;button.Content=Glyph.Labelled(armed?Glyph.Pause:Glyph.Play,text,!armed);
        button.ToolTip=armed?"Pause replay":"Resume replay";System.Windows.Automation.AutomationProperties.SetName(button,text+" replay");
    }
    private ReplaySaveButton SaveButton(){saveButtons.RemoveAll(w=>!w.TryGetTarget(out _));var button=new ReplaySaveButton(()=>_=SaveClipAsync(),()=>preferences.SaveShortcut);button.SetAvailable(CanSaveReplay);button.SetState(saveState);saveButtons.Add(new(button));return button;}
    private void UpdateSaveButtons(){for(int i=saveButtons.Count-1;i>=0;i--)if(saveButtons[i].TryGetTarget(out var button)){button.SetAvailable(CanSaveReplay);button.SetState(saveState);}else saveButtons.RemoveAt(i);}
    public async Task SaveClipAsync(int? length=null){
        if(!CanSaveReplay){NotificationRequested?.Invoke(recorder.Active?"Instant replay is off while you are recording your screen.":!armed?"Resume replay before saving a clip.":"Replay is not ready. Please try again shortly.");return;}
        if(!saveAdmission.TryEnter())return;pendingReplaySave=new(TaskCreationOptions.RunContinuationsAsynchronously);Guid request=saveRequest=Guid.NewGuid();saveState=1;UpdateSaveButtons();bool saved=false;
        try{if(changing)throw new InvalidOperationException("Capture is recovering. Please try again shortly.");string file=await Task.Run(()=>engine.SaveAsync(length??preferences.Seconds,request));saved=true;saveState=2;if(!quitting){SavedClipNotification?.Invoke(file);NotificationRequested?.Invoke("Replay saved: "+Path.GetFileName(file));}}
        catch(Exception e){saveState=0;NotificationRequested?.Invoke(e.Message);}finally{saveAdmission.Exit();pendingReplaySave.TrySetResult();pendingReplaySave=null;UpdateSaveButtons();}
        if(saved){await Task.Delay(1200);if(!quitting&&saveRequest==request){saveState=0;UpdateSaveButtons();}}
    }
    public async Task OpenSavedClipAsync(string path)
    {
        if(!await Task.Run(()=>File.Exists(path))){NotificationRequested?.Invoke("This file is no longer available.");return;}
        ShowHome();
        if(Path.GetExtension(path).Equals(".png",StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var image=await Task.Run(()=>LoadImage(path));
                if(!quitting)OpenScreenshotPreview(image);
            }
            catch(Exception e) when(e is IOException or NotSupportedException or UnauthorizedAccessException)
            {NotificationRequested?.Invoke("Could not open the screenshot.");}
            return;
        }
        ShowHomeTab(TabFor(path));
        OpenEditor(path,false,true);
    }
    private void OpenScreenshotPreview(ImageSource image)
    {
        clipViewer?.Close();
        var dpi=VisualTreeHelper.GetDpi(home!);
        var area=System.Windows.Forms.Screen.FromHandle(new WindowInteropHelper(home!).Handle).WorkingArea;
        var viewer=new Window{Owner=home,Title="FLICK Screenshot",WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,
            WindowStartupLocation=WindowStartupLocation.CenterOwner,ShowInTaskbar=false,Width=Math.Min(1200,area.Width/dpi.DpiScaleX*.9),
            Height=Math.Min(800,area.Height/dpi.DpiScaleY*.9),Background=ThemePalette.Surface,FontFamily=FontFamily,Icon=Icon};
        viewer.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/FLICK;component/Theme.xaml",UriKind.Relative)});
        var layout=new DockPanel{Margin=new Thickness(16)};
        var header=new DockPanel{Margin=new Thickness(0,0,0,10)};
        var closeButton=IconButton("M2,2 L14,14 M14,2 L2,14","Close screenshot",Muted,viewer.Close);
        DockPanel.SetDock(closeButton,Dock.Right);
        header.Children.Add(closeButton);
        header.Children.Add(Text("FLICK · Screenshot",16));
        DockPanel.SetDock(header,Dock.Top);
        layout.Children.Add(header);
        layout.Children.Add(new Image{Source=image,Stretch=Stretch.Uniform});
        viewer.Content=layout;
        viewer.KeyDown+=(_,e)=>{if(e.Key==Key.Escape)viewer.Close();};
        viewer.SourceInitialized+=(_,_)=>OverlayWindow.Round(viewer);
        viewer.Closed+=(_,_)=>{if(clipViewer==viewer)clipViewer=null;};
        clipViewer=viewer;
        viewer.Show();
    }
    private void ObserveUi(bool enabled){
        if(enabled==uiObserved)return;uiObserved=enabled;
        if(enabled){engine.Changed+=uiEngineChanged;engine.ClipsChanged+=uiClipsChanged;}else{engine.Changed-=uiEngineChanged;engine.ClipsChanged-=uiClipsChanged;}
    }
    private void ReleaseEditors(){clipViewer?.Close();listeningField?.CancelCapture();}
    private void UpdateStates(){for(int i=qualityControls.Count-1;i>=0;i--)if(qualityControls[i].TryGetTarget(out var control))control.Refresh();else qualityControls.RemoveAt(i);foreach(var update in stateUpdates.Values)update();UpdateSaveButtons();for(int i=shortcutFields.Count-1;i>=0;i--)if(shortcutFields[i].TryGetTarget(out var field))field.RefreshText();else shortcutFields.RemoveAt(i);}
    public void ToggleOverlay(){if(overlayWanted)HidePanel();else ShowOverlay();}
    // An ordinary opaque window: a transparent one is copied back from the GPU for every
    // frame, which stalls when a game keeps the GPU full.
    private const double OverlaySlide=24;
    private void CancelPresentationReady(){if(presentationReady is not null){CompositionTarget.Rendering-=presentationReady;presentationReady=null;}}
    private void WarmOverlayLayout(){
        if(quitting)return;
        new WindowInteropHelper(this).EnsureHandle();var bounds=OverlayWindow.ScreenBounds(this);
        Left=bounds.Left;Top=bounds.Top;Height=bounds.Height;
        overlayRoot.Measure(new Size(Width,Height));overlayRoot.Arrange(new Rect(0,0,Width,Height));overlayRoot.UpdateLayout();
    }
    public void ShowOverlay(bool keyboardInput=false){
        overlayWanted=true;overlayForeground=GetForegroundWindow();int version=++transition;
        CancelPresentationReady();presentation?.Remove(this);slide.X=-OverlaySlide;overlaySurface.Opacity=0;
        // Retain the existing controls/device list; no tree rebuild on the hotkey path.
        ObserveUi(true);_=engine.RefreshGalleryAsync();UpdateStates();WarmOverlayLayout();Show();OverlayWindow.ShowWithoutActivation(this);
        wasDown=(GetAsyncKeyState(1)&0x8000)!=0;dismissTimer.Start();if(!inspection)autoTimer.Start();
        // Submit a transparent staging frame before starting the single presentation clock.
        int staged=0;TimeSpan previous=TimeSpan.MinValue;
        presentationReady=(_,e)=>{
            if(e is RenderingEventArgs rendering){if(rendering.RenderingTime==previous)return;previous=rendering.RenderingTime;}
            if(version!=transition||!overlayWanted){CancelPresentationReady();return;}
            if(staged++==0)return;CancelPresentationReady();AnimatePresentation(-OverlaySlide,0,0,1,120);
        };
        CompositionTarget.Rendering+=presentationReady;
    }
    private void AnimatePresentation(double x0,double x1,double a0,double a1,int milliseconds){
        var board=new Storyboard();var duration=TimeSpan.FromMilliseconds(milliseconds);
        Timeline.SetDesiredFrameRate(board,60);
        var move=new DoubleAnimation(x0,x1,duration){EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut}};Storyboard.SetTarget(move,overlaySurface);Storyboard.SetTargetProperty(move,new PropertyPath("(UIElement.RenderTransform).(TranslateTransform.X)"));board.Children.Add(move);
        var alpha=new DoubleAnimation(a0,a1,duration){EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut}};Storyboard.SetTarget(alpha,overlaySurface);Storyboard.SetTargetProperty(alpha,new PropertyPath(OpacityProperty));board.Children.Add(alpha);
        presentation=board;board.Begin(this,true);
    }
    private void HidePanel(){
        overlayWanted=false;dismissTimer.Stop();if(preferenceTimer.IsEnabled){preferenceTimer.Stop();if(!inspection)_=Task.Run(()=>{try{preferences.Save();}catch(Exception e){Log(e.Message);}});}CancelPresentationReady();ReleaseEditors();if(home?.IsVisible!=true)ObserveUi(false);if(!IsVisible)return;
        transition++;presentation?.Remove(this);overlaySurface.Opacity=0;Hide();
    }
    private IntPtr Hook(IntPtr h,int message,IntPtr w,IntPtr l,ref bool handled){if(message==0x21){handled=true;return new IntPtr(3);}return IntPtr.Zero;}
    public void SetHotkeyState(bool[] accepted){int taken=Array.IndexOf(accepted,false);hotkeyWarning=taken<0?"":new[]{"Overlay","FLICK It","Screenshot","Quick clip","Record screen"}[taken]+" shortcut is in use";UpdateStates();}
    public async Task StopBeforeExitAsync(){quitting=true;armed=false;autoTimer.Stop();autoResumeTimer.Stop();listeningField?.CancelCapture();if(startupTask is not null)try{await startupTask.WaitAsync(TimeSpan.FromSeconds(20));}catch(Exception e){Log(e.Message);}await recorder.StopAsync();await engine.StopAsync();await engine.FinishPendingSaveAsync();await recorder.FinishSavesAsync();await Task.WhenAll(editExports.Values.Select(export=>export.Completion));quitting=true;home?.Close();}
    public void Release(){quitting=true;updateTimer.Stop();if(!inspection)Microsoft.Win32.SystemEvents.DisplaySettingsChanged-=DisplaySettingsChanged;updateLifetime.Cancel();preferenceTimer.Stop();dismissTimer.Stop();autoTimer.Stop();autoResumeTimer.Stop();ReleaseEditors();ObserveUi(false);CancelPresentationReady();presentation?.Remove(this);home?.Close();}
    public static void OpenFolder(string? file=null){Directory.CreateDirectory(ReplayEngine.SaveFolder);var p=new ProcessStartInfo("explorer.exe"){UseShellExecute=true};p.ArgumentList.Add(file is null?ReplayEngine.SaveFolder:Path.GetDirectoryName(file)!);Process.Start(p);}
    private static void Log(string message){Directory.CreateDirectory(ReplayEngine.DataFolder);File.AppendAllText(Path.Combine(ReplayEngine.DataFolder,"ui.log"),DateTimeOffset.Now.ToString("O")+" "+message+Environment.NewLine);}
}
