using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Automation;
using System.Windows.Threading;

namespace Flick;
// Preview and multi-segment editing share the same decoder.
internal sealed class ClipEditor : Grid
{
    private readonly string path;
    private readonly ReplayEngine engine;
    private readonly Action close;
    private readonly Grid mediaHost=new(){Background=Brushes.Black,ClipToBounds=true};
    private readonly Canvas videoCanvas=new(){ClipToBounds=true};
    private readonly MediaElement video=new(){LoadedBehavior=MediaState.Manual,UnloadedBehavior=MediaState.Close,Stretch=Stretch.Fill,Volume=0,ScrubbingEnabled=true};
    private readonly Slider timeline=new(){Minimum=0,TickFrequency=.1,Height=32,Background=Brushes.Transparent};
    private readonly VideoCropOverlay cropOverlay=new(){Visibility=Visibility.Collapsed};
    private readonly VideoEditPanel editPanel;
    private readonly Grid content=new(){Margin=new Thickness(24)};
    private readonly FrameworkElement header,fileLabel;
    private readonly Button fullscreenButton=new();
    private readonly TextBlock range=new(),total=new(),message=new(){TextWrapping=TextWrapping.Wrap,Foreground=ThemePalette.Muted};
    private readonly StackPanel trimArea=new();
    private readonly WrapPanel actions=new();
    private readonly DockPanel times=new();
    private readonly StackPanel audioTracks=new();
    private readonly List<(ClipFiles.AudioTrack Track,MediaElement Player,CheckBox Keep,Slider Level)> audio=new();
    private readonly CancellationTokenSource loading=new();
    private readonly List<string> audioFiles=new();
    private bool audioReady;
    private readonly Button play=new(),edit=new();
    private readonly Button previousClip=new(),nextClip=new(),mute=new();
    private readonly Button retry=new(){Content="Retry preview",HorizontalAlignment=HorizontalAlignment.Left,Visibility=Visibility.Collapsed};
    private bool muted,videoReady,fullscreen;
    private string? previewError;
    private readonly Slider previewVolume=new(){Minimum=0,Maximum=1,Width=104,VerticalAlignment=VerticalAlignment.Center,ToolTip="Playback volume only"};
    private readonly DispatcherTimer progress=new(DispatcherPriority.Render){Interval=TimeSpan.FromMilliseconds(30)};
    private readonly DispatcherTimer scrub=new(DispatcherPriority.Render){Interval=TimeSpan.FromMilliseconds(33)};
    private readonly DispatcherTimer seekResume=new(){Interval=TimeSpan.FromMilliseconds(180)};
    private bool resumeAfterSeek,resumePending;
    private ClipFiles.Info? info;
    private bool closed,playing,seeking,updating,trimming;
    private readonly Action<ClipFiles.EditSegment[],ClipFiles.VideoSize?,bool,int[],string?> queueSave;
    private double scrubPosition;
    private (Rect Clip,Matrix Transform)? currentFraming;
    private readonly TaskCompletionSource ready=new(),previewReady=new();
    private RoutedEventHandler opened=null!,ended=null!;private EventHandler<ExceptionRoutedEventArgs> failed=null!;
    internal Task Ready=>ready.Task;
    internal Task PreviewReady=>previewReady.Task;
    internal ClipEditor(string path,ReplayEngine engine,Action close,
        Action<ClipFiles.EditSegment[],ClipFiles.VideoSize?,bool,int[],string?> queueSave,bool trimming=true,Action<double,bool>? next=null,double volume=1,bool muted=false,Action<double,bool>? previous=null,Action? toggleFullscreen=null){
        this.path=path;this.engine=engine;this.close=close;this.trimming=trimming;this.queueSave=queueSave;this.muted=muted;
        editPanel=new VideoEditPanel(()=>timeline.Value);
        editPanel.Track.ScrubStarted+=BeginScrub;
        editPanel.Track.Seek+=position=>{if(info is not null&&seeking)QueueSeek(position);};
        editPanel.Track.ScrubEnded+=EndScrub;
        editPanel.Changed+=()=>{if(editPanel.Cropping&&(playing||resumePending))SetPlaying(false);Update();};
        cropOverlay.Changed+=editPanel.SetCrop;
        Focusable=true;
        System.Windows.Documents.TextElement.SetFontFamily(this,Typography.Inter);Background=ThemePalette.Surface;
        for(int i=0;i<9;i++)content.RowDefinitions.Add(new(){Height=i==2?new GridLength(1,GridUnitType.Star):GridLength.Auto});Children.Add(content);
        var heading=new DockPanel();var cancel=new Button{Width=38,Height=38,Padding=new Thickness(0),Content=Glyph.Icon("M6,6 L18,18 M18,6 L6,18",13)};
        AutomationProperties.SetName(cancel,"Close preview");cancel.ToolTip="Close preview";cancel.Click+=(_,_)=>Dismiss();DockPanel.SetDock(cancel,Dock.Right);heading.Children.Add(cancel);
        var headingText=new TextBlock{Text=trimming?"Edit Video":"Clip preview",FontSize=20,FontWeight=FontWeights.Bold,Foreground=ThemePalette.Foreground,VerticalAlignment=VerticalAlignment.Center};
        heading.Children.Add(headingText);header=heading;content.Children.Add(header);
        fileLabel=new TextBlock{Text=Shell.ClipTitle(path)+"  ·  "+File.GetLastWriteTime(path).ToString("dd MMM"),ToolTip=Path.GetFileName(path),Foreground=ThemePalette.Muted,TextTrimming=TextTrimming.CharacterEllipsis,Margin=new Thickness(0,0,0,12)};
        content.Children.Add(fileLabel);
        videoCanvas.Children.Add(video);mediaHost.Children.Add(videoCanvas);
        SetZIndex(cropOverlay,1);mediaHost.Children.Add(cropOverlay);content.Children.Add(mediaHost);
        mediaHost.SizeChanged+=(_,_)=>{RoundVideo();ApplyFraming();};
        // Volume on the left, transport in the middle, view actions on the right.
        var controls=new Grid{Margin=new Thickness(0,4,0,0)};
        controls.ColumnDefinitions.Add(new());
        controls.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        controls.ColumnDefinitions.Add(new());
        var playback=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
        SetColumn(playback,1);controls.Children.Add(playback);
        play.Tag=Accented;play.SetResourceReference(StyleProperty,"PlayButton");play.Margin=new Thickness(8,0,8,0);
        play.Effect=new System.Windows.Media.Effects.DropShadowEffect{Color=ThemePalette.Accent.Color,BlurRadius=20,ShadowDepth=2,Opacity=.6};
        static Button Tool(Button button){button.SetResourceReference(StyleProperty,"ToolButton");button.Foreground=ThemePalette.Foreground;button.Padding=new Thickness(11,9,11,9);button.VerticalAlignment=VerticalAlignment.Center;return button;}
        Tool(previousClip);Tool(nextClip);Tool(mute);
        SetPlayIcon();
        SetIcon(nextClip,"M4,3 L4,17 L14,10 Z M16,3 L16,17 L18,17 L18,3 Z","Next clip");
        play.Click+=(_,_)=>TogglePlayback();
        mediaHost.MouseLeftButtonUp+=(_,e)=>{if(!editPanel.Cropping&&TogglePlayback())e.Handled=true;};
        SetIcon(previousClip,"M16,3 L16,17 L6,10 Z M4,3 L4,17 L2,17 L2,3 Z","Previous clip");
        previousClip.IsEnabled=previous is not null;
        previousClip.Click+=(_,_)=>{if(!closed)previous?.Invoke(previewVolume.Value,this.muted);};
        playback.Children.Add(previousClip);
        playback.Children.Add(Tool(Button("−5s",()=>SeekRelative(-5))));
        playback.Children.Add(play);
        playback.Children.Add(Tool(Button("+5s",()=>SeekRelative(5))));
        nextClip.IsEnabled=next is not null;
        nextClip.ToolTip=next is null?"Last clip in the gallery":"Play the next clip in gallery order";
        nextClip.Click+=(_,_)=>{if(!closed)next?.Invoke(previewVolume.Value,this.muted);};
        playback.Children.Add(nextClip);
        times.Margin=new Thickness(2,0,2,0);
        foreach(var time in new[]{range,total}){time.Foreground=ThemePalette.Muted;time.FontSize=12;}
        DockPanel.SetDock(total,Dock.Right);times.Children.Add(total);times.Children.Add(range);
        var volumeControls=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Left};
        RefreshMuteIcon();
        mute.Click+=(_,_)=>ToggleMute();
        volumeControls.Children.Add(mute);
        System.Windows.Automation.AutomationProperties.SetName(previewVolume,"Playback volume");
        previewVolume.Value=volume;SliderDrag.Attach(previewVolume,14);previewVolume.Height=36;
        // Turning the volume up is a clear request to hear it.
        previewVolume.ValueChanged+=(_,e)=>{if(this.muted&&e.NewValue>e.OldValue){this.muted=false;RefreshMuteIcon();}ApplyPreviewVolume();};
        volumeControls.Children.Add(previewVolume);controls.Children.Add(volumeControls);
        edit.HorizontalAlignment=HorizontalAlignment.Right;edit.VerticalAlignment=VerticalAlignment.Center;
        edit.FontWeight=FontWeights.SemiBold;
        edit.Click+=(_,_)=>{
            this.trimming=!this.trimming;
            headingText.Text=this.trimming?"Edit Video":"Clip preview";
            if(!this.trimming)editPanel.StopCrop();
            RoundVideo();Update();
        };
        var viewerActions=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Right};
        viewerActions.Children.Add(edit);
        if(toggleFullscreen is not null)
        {
            fullscreenButton.Click+=(_,_)=>{if(!closed)toggleFullscreen();};
            viewerActions.Children.Add(fullscreenButton);
            SetFullscreenIcon();
        }
        SetColumn(viewerActions,2);
        controls.Children.Add(viewerActions);
        timeline.SetResourceReference(StyleProperty,"ScrubberSlider");timeline.Margin=new Thickness(0,8,0,0);timeline.Cursor=Cursors.Hand;
        content.Children.Add(timeline);content.Children.Add(times);content.Children.Add(controls);
        trimArea.Children.Add(editPanel);
        var export=new Grid{Margin=new Thickness(0,8,0,0)};
        export.ColumnDefinitions.Add(new());
        export.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        export.Children.Add(new Expander{Header="Export audio tracks",Foreground=ThemePalette.Foreground,
            Content=new SmoothScrollViewer{Content=audioTracks,MaxHeight=84,VerticalScrollBarVisibility=ScrollBarVisibility.Hidden}});
        actions.HorizontalAlignment=HorizontalAlignment.Right;
        actions.VerticalAlignment=VerticalAlignment.Top;
        actions.Children.Add(Button("Save as New File",()=>Save(false)));
        actions.Children.Add(Button("Overwrite Current File",()=>Save(true)));
        SetColumn(actions,1);
        export.Children.Add(actions);
        trimArea.Children.Add(export);
        content.Children.Add(trimArea);content.Children.Add(message);content.Children.Add(retry);retry.Click+=(_,_)=>OpenVideo();for(int i=0;i<content.Children.Count;i++)Grid.SetRow(content.Children[i],i);
        timeline.AddHandler(Thumb.DragStartedEvent,new DragStartedEventHandler((_,_)=>BeginScrub()));timeline.AddHandler(Thumb.DragCompletedEvent,new DragCompletedEventHandler((_,_)=>EndScrub()));
        timeline.PreviewMouseLeftButtonDown+=(_,e)=>{if(info is null)return;BeginScrub();e.Handled=true;SeekFraction(PointerFraction(e));timeline.CaptureMouse();};
        timeline.PreviewMouseMove+=(_,e)=>{if(timeline.IsMouseCaptured&&e.LeftButton==System.Windows.Input.MouseButtonState.Pressed)SeekFraction(PointerFraction(e));};
        timeline.PreviewMouseLeftButtonUp+=(_,_)=>EndScrub();
        timeline.LostMouseCapture+=(_,_)=>EndScrub();
        timeline.ValueChanged+=(_,_)=>{if(!updating&&seeking)QueueSeek(timeline.Value);};
        opened=(_,_)=>{
            if(closed)return;
            videoReady=true;previewError=null;retry.Visibility=Visibility.Collapsed;
            video.Position=TimeSpan.Zero;EnablePlayback();Update();previewReady.TrySetResult();
        };
        ended=(_,_)=>{if(!playing)return;SetPlaying(false);Seek(this.trimming?editPanel.NextKept(0)??0:0);};
        failed=(_,e)=>{
            if(closed)return;
            ShowPreviewError(e.ErrorException);
        };
        video.MediaOpened+=opened;video.MediaEnded+=ended;video.MediaFailed+=failed;
        progress.Tick+=(_,_)=>{
            if(closed||!IsVisible){SetPlaying(false);return;}
            double position=video.Position.TotalSeconds;
            if(this.trimming&&!editPanel.IsKept(position))
            {
                if(editPanel.NextKept(position) is double nextPosition){Seek(nextPosition);return;}
                SetPlaying(false);Update();return;
            }
            if(playing)foreach(var item in audio)
                if(Math.Abs(item.Player.Position.TotalSeconds-position)>.12)item.Player.Position=video.Position;
            Update();
        };
        scrub.Tick+=(_,_)=>{scrub.Stop();if(seeking&&!closed)SeekVideo(scrubPosition);};
        seekResume.Tick+=(_,_)=>{seekResume.Stop();bool resume=resumePending;resumePending=false;if(!closed&&!seeking&&IsVisible)SetPlaying(resume);};
        void Hotkeys(object sender,KeyEventArgs e)
        {
            // Text and size boxes keep their normal keys.
            if(Keyboard.Modifiers!=ModifierKeys.None||closed||!IsVisible||Keyboard.FocusedElement is TextBox or ComboBox or ComboBoxItem)return;
            switch(e.Key)
            {
                // Handled here even when a button has focus, so Space never presses that button instead.
                case Key.Space:if(!e.IsRepeat)TogglePlayback();break;
                case Key.M:if(!e.IsRepeat)ToggleMute();break;
                case Key.Left:SeekRelative(-5);break;
                case Key.Right:SeekRelative(5);break;
                case Key.Up:previewVolume.Value=Math.Clamp(previewVolume.Value+.05,0,1);break;
                case Key.Down:previewVolume.Value=Math.Clamp(previewVolume.Value-.05,0,1);break;
                case Key.F when toggleFullscreen is not null:if(!e.IsRepeat)toggleFullscreen();break;
                case Key.Escape when fullscreen&&toggleFullscreen is not null:if(!e.IsRepeat)toggleFullscreen();break;
                default:return;
            }
            e.Handled=true;
        }
        // On the window, because focus can sit outside this view after a click.
        Window? keyWindow=null;
        Loaded+=(_,_)=>{if(keyWindow is null&&Window.GetWindow(this) is {} owner){keyWindow=owner;owner.PreviewKeyDown+=Hotkeys;}};
        Unloaded+=(_,_)=>{if(keyWindow is not null){keyWindow.PreviewKeyDown-=Hotkeys;keyWindow=null;}};
        IsVisibleChanged+=(_,_)=>{if(!IsVisible&&!closed)CloseForHide();};Unloaded+=(_,_)=>Release();
        Loaded+=async(_,_)=>{Focus();await LoadAsync();};Update();
    }
    private static Button Button(string text,Action action){var button=new Button{Content=text,FontWeight=FontWeights.SemiBold};button.Click+=(_,_)=>action();return button;}
    private static readonly object Accented=new();
    private static void SetIcon(Button button,string geometry,string label){
        button.Content=new System.Windows.Shapes.Path{Data=Geometry.Parse(geometry),Stroke=ThemePalette.Foreground,
            StrokeThickness=1.7,Width=15,Height=15,Stretch=Stretch.Uniform};
        if(ReferenceEquals(button.Tag,Accented))((System.Windows.Shapes.Path)button.Content).Stroke=ThemePalette.OnAccent;
        button.ToolTip=label;AutomationProperties.SetName(button,label);
    }
    private void SetPlayIcon()=>SetIcon(play,playing?"M6,3 L6,17 M13,3 L13,17":"M5,3 L16,10 L5,17 Z",playing?"Pause (Space)":"Play (Space)");
    private void SetFullscreenIcon()=>SetIcon(fullscreenButton,
        fullscreen?"M2,7 L7,7 L7,2 M13,2 L13,7 L18,7 M2,13 L7,13 L7,18 M13,18 L13,13 L18,13":
            "M2,7 L2,2 L7,2 M13,2 L18,2 L18,7 M2,13 L2,18 L7,18 M13,18 L18,18 L18,13",
        fullscreen?"Exit fullscreen (Esc)":"Fullscreen (F)");
    internal void SetFullscreen(bool enabled)
    {
        if(fullscreen==enabled)return;
        fullscreen=enabled;
        if(enabled)editPanel.StopCrop();
        var visibility=enabled?Visibility.Collapsed:Visibility.Visible;
        header.Visibility=fileLabel.Visibility=edit.Visibility=visibility;
        content.Margin=enabled?new Thickness(0):new Thickness(24);
        SetFullscreenIcon();
        RoundVideo();Update();
        Focus();
    }
    private void RefreshMuteIcon()=>SetIcon(mute,muted?"M2,8 L6,8 L11,3 L11,21 L6,16 L2,16 Z M15,9 L21,15 M21,9 L15,15":
        "M2,8 L6,8 L11,3 L11,21 L6,16 L2,16 Z M15,8 Q20,12 15,16 M18,4 Q27,12 18,20",muted?"Unmute (M)":"Mute (M)");
    private void ToggleMute(){muted=!muted;RefreshMuteIcon();ApplyPreviewVolume();}
    private void EnablePlayback(){
        play.IsEnabled=videoReady&&audioReady;
        if(play.IsEnabled)SetPlaying(!trimming);
    }
    private void OpenVideo(){
        if(closed)return;
        SetPlaying(false);videoReady=false;play.IsEnabled=false;previewError=null;retry.Visibility=Visibility.Collapsed;
        message.Text="Loading preview...";
        try{
            LocalPaths.Require(path);
            if(!File.Exists(path))throw new FileNotFoundException();
            video.Close();video.Source=new Uri(path,UriKind.Absolute);video.Play();video.Pause();
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException){
            ShowPreviewError(e);
        }
    }
    private void ShowPreviewError(Exception error){
        SetPlaying(false);videoReady=false;play.IsEnabled=false;
        bool missing=!File.Exists(path);
        previewError=missing?"This clip is missing or was moved. Close the preview to refresh the clips list.":
            $"Windows could not play this preview (0x{error.HResult:X8}). Try again or open the clip from its folder.";
        message.Text=previewError;retry.Visibility=missing?Visibility.Collapsed:Visibility.Visible;
        if(missing)_=engine.RefreshGalleryAsync();
        PrivateLog.Write("preview.log",$"Video preview failed (0x{error.HResult:X8}).");
        previewReady.TrySetException(error);
    }
    private async Task LoadAsync(){
        actions.IsEnabled=false;play.IsEnabled=false;message.Text="Loading clip...";
        try{
            string localPath=LocalPaths.Require(path);
            if(!File.Exists(localPath))throw new FileNotFoundException();
            var result=await ClipFiles.ProbeAsync(localPath,loading.Token);if(closed||!IsVisible)return;
            info=result;timeline.Maximum=info.Duration;editPanel.Load(info);
            OpenVideo();
            await PrepareAudioAsync(info);if(closed)return;
            audioReady=true;actions.IsEnabled=true;EnablePlayback();Update();
        }
        catch(Exception e){
            if(!closed){
                ShowPreviewError(e);
                retry.Visibility=Visibility.Collapsed;
                if(File.Exists(path))message.Text="Could not prepare this clip for preview. Try reopening it or play the file from its folder.";
            }
        }
        finally{ready.TrySetResult();}
    }
    private async Task PrepareAudioAsync(ClipFiles.Info clip){
        string cache=Path.Combine(ReplayEngine.DataFolder,".cache","audio");Directory.CreateDirectory(cache);
        foreach(var track in AudioCompatibility.Editable(clip.Audio)){
            string file=Path.Combine(cache,Guid.NewGuid().ToString("N")+".m4a");audioFiles.Add(file);
            await ReplayEngine.RunToolAsync("ffmpeg",["-v","error","-nostdin","-i",path,"-map","0:"+track.Stream,"-c","copy","-f","mp4",file],TimeSpan.FromSeconds(60),loading.Token);
            if(closed){try{File.Delete(file);}catch(IOException){}return;}
            var player=new MediaElement{LoadedBehavior=MediaState.Manual,UnloadedBehavior=MediaState.Close,Width=1,Height=1,Opacity=0,IsHitTestVisible=false,Volume=1};mediaHost.Children.Add(player);
            var keep=new CheckBox{IsChecked=true,Margin=new Thickness(8,0,8,0)};var level=new Slider{Minimum=0,Maximum=1,Value=1,Width=140,ToolTip="Preview volume only."};
            var row=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,6,0,6)};row.Children.Add(keep);row.Children.Add(new TextBlock{Text=track.Title,Width=160,VerticalAlignment=VerticalAlignment.Center,Foreground=ThemePalette.Foreground});SliderDrag.Attach(level,14);row.Children.Add(level);audioTracks.Children.Add(row);keep.ToolTip="Keep this audio track in the saved edit.";
            keep.Click+=(_,_)=>ApplyPreviewVolume();level.ValueChanged+=(_,_)=>ApplyPreviewVolume();audio.Add((track,player,keep,level));ApplyPreviewVolume();player.Source=new Uri(file);player.Play();player.Pause();
        }
        if(clip.Audio.Length>0)audioTracks.Children.Add(new TextBlock{Text="Select which audio tracks to save. Volume sliders affect preview playback.",FontSize=11,Foreground=ThemePalette.Muted,TextWrapping=TextWrapping.Wrap});
    }
    private void ApplyPreviewVolume()
    {
        foreach(var item in audio)item.Player.Volume=!muted&&item.Keep.IsChecked==true?previewVolume.Value*item.Level.Value:0;
    }
    // The dot travels the width minus its own size, so map the pointer the same way or it drifts from the cursor.
    private double PointerFraction(MouseEventArgs e)=>SliderDrag.Fraction(e.GetPosition(timeline).X,timeline.ActualWidth,ThumbSize);
    private const double ThumbSize=16;
    internal void SeekFraction(double fraction){if(info is null||closed)return;double value=info.Duration*Math.Clamp(fraction,0,1);if(seeking)QueueSeek(value);else Seek(value);}
    private void BeginScrub(){
        if(seeking||closed||info is null)return;
        bool resume=playing||resumePending;SetPlaying(false);resumeAfterSeek=resume;seeking=true;scrubPosition=timeline.Value;
        foreach(var item in audio)item.Player.IsMuted=true;
    }
    private void EndScrub(){
        if(!seeking)return;
        scrub.Stop();seeking=false; // Clear before releasing capture, which raises LostMouseCapture.
        if(timeline.IsMouseCaptured)timeline.ReleaseMouseCapture();
        if(closed)return;
        SeekVideo(scrubPosition);foreach(var item in audio)item.Player.Position=video.Position;
        resumePending=resumeAfterSeek;seekResume.Stop();seekResume.Start();
    }
    private void QueueSeek(double value){
        if(closed)return;
        scrubPosition=value;updating=true;timeline.Value=value;updating=false;
        if(trimming)editPanel.SetPlayhead(value);
        ShowTime(value);
        // Keep only the newest request. Audio stays paused and is positioned once on release.
        if(!scrub.IsEnabled)scrub.Start();
    }
    private void SeekVideo(double value){anchor=Math.Clamp(value,0,info?.Duration??double.MaxValue);sinceAnchor.Restart();sinceSeek.Restart();video.Position=TimeSpan.FromSeconds(Math.Clamp(value,0,info?.Duration??double.MaxValue));updating=true;timeline.Value=value;updating=false;Update();}
    private void Seek(double value){if(closed)return;SeekVideo(value);foreach(var item in audio)item.Player.Position=video.Position;}
    private void SeekRelative(double seconds)
    {
        if(!videoReady||closed||seeking)return;
        Seek(video.Position.TotalSeconds+seconds);
    }
    private bool TogglePlayback()
    {
        if(!videoReady||!audioReady||!play.IsEnabled||closed)return false;
        bool next=!(playing||resumePending||(seeking&&resumeAfterSeek));
        EndScrub();
        if(next&&trimming)
        {
            editPanel.StopCrop();
            double position=video.Position.TotalSeconds;
            if(!editPanel.IsKept(position))
            {
                if((editPanel.NextKept(position)??editPanel.NextKept(0)) is not double kept)return false;
                Seek(kept);
            }
        }
        SetPlaying(next);
        return true;
    }
    private void SetPlaying(bool value){seekResume.Stop();resumePending=false;playing=value;SetPlayIcon();foreach(var item in audio)item.Player.IsMuted=seeking;CompositionTarget.Rendering-=FollowPlayback;if(value){anchor=timeline.Value;sinceAnchor.Restart();CompositionTarget.Rendering+=FollowPlayback;video.Play();foreach(var item in audio){item.Player.Position=video.Position;item.Player.Play();}progress.Start();}else{video.Pause();foreach(var item in audio)item.Player.Pause();progress.Stop();}}
    private double anchor;
    private readonly System.Diagnostics.Stopwatch sinceAnchor=new(),sinceSeek=new();
    // Runs once per screen refresh while playing. The player reports its position in coarse steps, so the playhead
    // runs on a clock and is eased toward the reported position; a real jump, such as a seek, is taken at once.
    private void FollowPlayback(object? sender,EventArgs e)
    {
        if(closed||seeking||!playing||info is null)return;
        double reported=video.Position.TotalSeconds,shown=anchor+sinceAnchor.Elapsed.TotalSeconds,error=reported-shown;
        // Just after a seek the player still reports the old spot for a moment.
        bool settling=sinceSeek.IsRunning&&sinceSeek.ElapsedMilliseconds<300;
        shown=Math.Abs(error)<=.2?shown+error*.05:settling?shown:reported;
        anchor=shown;sinceAnchor.Restart();
        shown=Math.Clamp(shown,0,info.Duration);
        updating=true;timeline.Value=shown;updating=false;
        if(trimming)editPanel.SetPlayhead(shown);
        ShowTime(shown);
    }
    private void ShowTime(double seconds)
    {
        if(info is null)return;
        static string Format(double value)=>TimeSpan.FromSeconds(Math.Max(0,value)).ToString(@"m\:ss\.f",System.Globalization.CultureInfo.InvariantCulture);
        string now=Format(seconds);if(range.Text!=now)range.Text=now;
        string end=Format(info.Duration);if(total.Text!=end)total.Text=end;
    }
    // Rounded corners in the window, full frame in fullscreen or while the crop handles need the corners.
    private void RoundVideo()=>mediaHost.Clip=fullscreen||trimming?null:new RectangleGeometry(new Rect(0,0,mediaHost.ActualWidth,mediaHost.ActualHeight),12,12);
    private void Update(){
        trimArea.Visibility=trimming&&!fullscreen?Visibility.Visible:Visibility.Collapsed;if(!Equals(edit.Tag,trimming)){edit.Tag=trimming;edit.Content=trimming?"Close editor":Glyph.Labelled("M4,20 L8,19 L19,8 L16,5 L5,16 Z","Edit video");AutomationProperties.SetName(edit,trimming?"Close editor":"Edit video");}
        // The editor has its own timeline, which already shows the times.
        timeline.Visibility=times.Visibility=trimming&&!fullscreen?Visibility.Collapsed:Visibility.Visible;
        if(trimming)editPanel.SetPlayhead(timeline.Value);
        ApplyFraming();
        if(info is null)return;ShowTime(timeline.Value);
        if(previewError is not null)return;
        message.Text=trimming&&editPanel.Cropping?"Drag the crop edges or corners. This crop applies to the selected segment.":"";
    }

    private void ApplyFraming()
    {
        bool cropMode=trimming&&editPanel.Cropping&&videoReady;
        cropOverlay.Visibility=cropMode?Visibility.Visible:Visibility.Collapsed;
        if(info is null||info.Width<2||info.Height<2||!videoReady||mediaHost.ActualWidth<=0||mediaHost.ActualHeight<=0)return;
        var area=new Rect(0,0,mediaHost.ActualWidth,mediaHost.ActualHeight);
        var source=Fit(area,info.Width,info.Height);
        Canvas.SetLeft(video,source.Left);Canvas.SetTop(video,source.Top);
        video.Width=source.Width;video.Height=source.Height;
        if(cropMode)cropOverlay.Refresh(source,editPanel.CurrentCrop);
        var crop=trimming&&!cropMode?editPanel.CropAt(timeline.Value):null;
        var target=editPanel.PreviewSize();
        if(!trimming||cropMode||(crop is null&&target.Width==info.Width&&target.Height==info.Height))
        {
            if(currentFraming is not null){video.Clip=null;video.RenderTransform=Transform.Identity;currentFraming=null;}
            return;
        }
        var pixels=(crop??ClipFiles.VideoCrop.Full).Pixels(new ClipFiles.VideoSize(info.Width,info.Height));
        var actual=new Rect(source.Width*pixels.X/info.Width,source.Height*pixels.Y/info.Height,
            source.Width*pixels.Width/info.Width,source.Height*pixels.Height/info.Height);
        var canvas=Fit(area,target.Width,target.Height);
        var destination=Fit(canvas,pixels.Width,pixels.Height);
        double scale=destination.Width/actual.Width;
        var transform=new Matrix(scale,0,0,scale,destination.Left-source.Left-actual.Left*scale,destination.Top-source.Top-actual.Top*scale);
        if(currentFraming==(actual,transform))return;
        currentFraming=(actual,transform);
        video.Clip=new RectangleGeometry(actual);
        video.RenderTransform=new MatrixTransform(transform);
    }

    private static Rect Fit(Rect area,int width,int height)
    {
        double scale=Math.Min(area.Width/width,area.Height/height);
        double w=width*scale,h=height*scale;
        return new Rect(area.X+(area.Width-w)/2,area.Y+(area.Height-h)/2,w,h);
    }

    private void Save(bool overwrite)
    {
        if(closed||info is null)return;
        var segments=editPanel.Kept();
        ClipFiles.VideoSize? size=null;
        string? error=null;
        try
        {
            if(segments.Length==0)throw new InvalidDataException("Keep at least one segment before exporting.");
            size=editPanel.Resized();
        }
        catch(InvalidDataException e){error=e.Message;}
        int[] keep=audio.Where(a=>a.Keep.IsChecked==true).Select(a=>a.Track.Ordinal).ToArray();
        Dismiss();
        queueSave(segments,size,overwrite,keep,error);
    }
    private void Release(){CompositionTarget.Rendering-=FollowPlayback;progress.Stop();scrub.Stop();seekResume.Stop();resumePending=false;seeking=false;playing=false;video.Stop();video.Source=null;video.Close();foreach(var item in audio){item.Player.Stop();item.Player.Source=null;item.Player.Close();}}
    private void Finish(){loading.Cancel();ready.TrySetCanceled();previewReady.TrySetCanceled();video.MediaOpened-=opened;video.MediaEnded-=ended;video.MediaFailed-=failed;Release();string[] disposableFiles=audioFiles.ToArray();foreach(var item in audio)mediaHost.Children.Remove(item.Player);videoCanvas.Children.Remove(video);audioFiles.Clear();audio.Clear();audioTracks.Children.Clear();
        _=Task.Run(async()=>{foreach(string file in disposableFiles)for(int attempt=0;attempt<6;attempt++){try{File.Delete(file);break;}catch(IOException){await Task.Delay(60);}catch(UnauthorizedAccessException){break;}}});}
    internal void CloseForHide(){if(closed)return;closed=true;Finish();Dispatcher.BeginInvoke(close);}
    private void Dismiss(){closed=true;Finish();close();}
}
