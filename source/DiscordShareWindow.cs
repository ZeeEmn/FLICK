using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Shell;

namespace Flick;

internal sealed class DiscordShareWindow : Window
{
    internal DiscordShareWindow(Window owner,string path,bool external)
    {
        Owner=owner;Title="Send to Discord";Width=460;SizeToContent=SizeToContent.Height;
        WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.NoResize;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        ShowInTaskbar=false;Background=ThemePalette.Surface;Foreground=ThemePalette.Foreground;FontFamily=owner.FontFamily;Icon=owner.Icon;
        WindowChrome.SetWindowChrome(this,new WindowChrome{CaptionHeight=0,ResizeBorderThickness=new Thickness(0),GlassFrameThickness=new Thickness(0)});
        SourceInitialized+=(_,_)=>OverlayWindow.Round(this);
        Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/FLICK;component/Theme.xaml",UriKind.Relative)});

        static TextBlock Label(string text,double top=12)=>new(){Text=text,Foreground=ThemePalette.Muted,FontSize=12,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,top,0,4)};
        static TextBlock Heading(string text)=>new(){Text=text,FontSize=17,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,2)};
        static Button Quiet(string text)=>new(){Content=text,FontSize=12,Margin=new Thickness(0,6,8,0)};
        var body=new StackPanel{Margin=new Thickness(20,12,20,18)};
        var root=new StackPanel();root.Children.Add(Shell.DialogHeader(this,"Send to Discord"));root.Children.Add(body);Content=root;

        // Shown until a channel is connected, or when adding another one.
        var setup=new StackPanel();body.Children.Add(setup);
        setup.Children.Add(Heading("Connect Discord"));
        setup.Children.Add(Label("FLICK wants to open your browser to connect a channel. Pick a server and a channel there, then click Authorize.",4));
        setup.Children.Add(Label("FLICK can post in that channel and see your server names. It can't read your messages.",4));

        var sharing=new StackPanel();body.Children.Add(sharing);
        sharing.Children.Add(Label("Send to",4));
        var channels=new ComboBox{DisplayMemberPath=nameof(DiscordChannel.Name)};sharing.Children.Add(channels);
        var links=new StackPanel{Orientation=Orientation.Horizontal};sharing.Children.Add(links);
        var another=Quiet("Add another");var reset=Quiet("Reset link");var remove=Quiet("Disconnect");
        reset.ToolTip="Turns the old link off and connects again. Use it if anything appears in your channel that you didn't send.";
        remove.ToolTip="FLICK stops posting here. Your Discord channel and its messages stay as they are.";
        links.Children.Add(another);links.Children.Add(reset);links.Children.Add(remove);
        sharing.Children.Add(Label("Message (optional)"));
        var message=new TextBox{MaxLength=DiscordShare.MaximumMessage,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,Height=64,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};sharing.Children.Add(message);
        sharing.Children.Add(Label("Big clips are shrunk to fit Discord. Your original stays the same.",6));

        body.Children.Add(new TextBlock{Text=Path.GetFileName(path),Foreground=ThemePalette.Muted,FontSize=11,TextTrimming=TextTrimming.CharacterEllipsis,Margin=new Thickness(0,8,0,0)});
        var state=Label("",8);state.Foreground=ThemePalette.Foreground;body.Children.Add(state);
        var actions=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,8,0,0)};body.Children.Add(actions);
        var back=new Button{Content="Back"};var close=new Button{Content="Close"};var keep=new Button{Content="Connect Discord"};var send=new Button{Content="Send"};
        foreach(var button in new[]{back,close,keep,send})actions.Children.Add(button);

        CancellationTokenSource? work=null;
        // Starts as soon as the window opens, so the clip is often ready before the message is typed.
        Task<string>? preparing=null;var stopPreparing=new CancellationTokenSource();bool shrinking=false,waiting=false;
        Task<string> Prepare()
        {
            if(preparing is null||preparing.IsFaulted||preparing.IsCanceled)
                preparing=DiscordShare.PrepareAsync(path,external,new Progress<string>(_=>{shrinking=true;if(waiting)state.Text="Shrinking your clip to fit Discord…";}),stopPreparing.Token);
            return preparing;
        }
        var saved=DiscordShare.Load();
        void Page(bool connecting)
        {
            connecting|=saved.Count==0;
            setup.Visibility=keep.Visibility=connecting?Visibility.Visible:Visibility.Collapsed;
            sharing.Visibility=send.Visibility=connecting?Visibility.Collapsed:Visibility.Visible;
            back.Visibility=connecting&&saved.Count>0?Visibility.Visible:Visibility.Collapsed;
            keep.IsDefault=connecting;state.Text="";
        }
        void Refresh(DiscordChannel? select)
        {
            channels.ItemsSource=null;channels.ItemsSource=saved;channels.SelectedItem=select??saved.FirstOrDefault();
            Page(false);
        }
        void Busy(bool busy)
        {
            setup.IsEnabled=sharing.IsEnabled=keep.IsEnabled=back.IsEnabled=send.IsEnabled=!busy;
            close.Content=busy?"Cancel":"Close";
        }
        Refresh(null);
        another.Click+=(_,_)=>Page(true);
        back.Click+=(_,_)=>Page(false);
        keep.Click+=async(_,_)=>await ConnectAsync();
        async Task ConnectAsync()
        {
            Busy(true);state.Text="Finish in your browser…";
            using(work=new CancellationTokenSource())
            {
                try
                {
                    var entry=await DiscordConnect.ConnectAsync(work.Token);
                    var replaced=saved.Where(c=>entry.ChannelId is not null&&c.ChannelId==entry.ChannelId).ToArray();
                    entry=DiscordShare.Add(saved,entry);DiscordShare.Save(saved);
                    foreach(var old in replaced)if(old.Url!=entry.Url&&DiscordShare.Parse(old.Url) is {} unused)_=DiscordShare.RevokeAsync(unused);
                    Busy(false);Refresh(entry);state.Text="Connected. You can send your clip now.";Activate();
                }
                catch(OperationCanceledException){Busy(false);state.Text="Cancelled.";}
                catch(IOException e){Busy(false);state.Text=e.Message;}
                // Anything else, such as an answer in an unexpected shape, must not close FLICK.
                catch(Exception e){Busy(false);state.Text="Couldn't connect to Discord. Try again.";PrivateLog.Write("discord.log","Connect failed: "+e.GetType().Name);}
            }
            work=null;
        }
        reset.Click+=async(_,_)=>{if(await DisconnectAsync())await ConnectAsync();};
        remove.Click+=async(_,_)=>await DisconnectAsync();
        // Turns the link off at Discord, then forgets it. True when it no longer works for anyone.
        async Task<bool> DisconnectAsync()
        {
            if(channels.SelectedItem is not DiscordChannel channel)return false;
            try
            {
                Busy(true);state.Text="Turning the link off…";
                bool off=DiscordShare.Parse(channel.Url) is {} url&&await DiscordShare.RevokeAsync(url);
                if(!off){Busy(false);state.Text="Couldn't reach Discord, so the link is still on. Check your internet and try again.";return false;}
                saved.Remove(channel);DiscordShare.Save(saved);Busy(false);Refresh(null);state.Text="Disconnected.";
                return true;
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException){Busy(false);state.Text=e.Message;return false;}
        }
        send.Click+=async(_,_)=>
        {
            if(channels.SelectedItem is not DiscordChannel channel||DiscordShare.Parse(channel.Url) is not {} url)return;
            Busy(true);
            using(work=new CancellationTokenSource())
            {
                try
                {
                    waiting=true;state.Text=shrinking?"Shrinking your clip to fit Discord…":"Getting your clip ready…";
                    string prepared;try{prepared=await Prepare().WaitAsync(work.Token);}finally{waiting=false;}
                    state.Text="Sending to "+channel.Name+"…";
                    await DiscordShare.SendAsync(url,prepared,message.Text,work.Token);
                    state.Text="Sent! Check "+channel.Name+" in Discord.";message.Clear();
                }
                catch(OperationCanceledException){state.Text="Cancelled. If it was almost done, check Discord before sending again.";}
                catch(Exception e){state.Text=e.Message;PrivateLog.Write("discord.log","Send failed: "+e.GetType().Name);}
            }
            work=null;Busy(false);
        };
        close.Click+=(_,_)=>{if(work is {} active)active.Cancel();else Close();};
        PreviewKeyDown+=(_,e)=>{if(e.Key==System.Windows.Input.Key.Escape){if(work is {} active)active.Cancel();else Close();e.Handled=true;}};
        Loaded+=(_,_)=>{if(saved.Count>0)_=Prepare().ContinueWith(t=>_=t.Exception,TaskScheduler.Default);};
        Closed+=async(_,_)=>
        {
            work?.Cancel();stopPreparing.Cancel();
            // The prepared copy exists only to be uploaded, so remove it once nothing is reading it.
            try{string copy=preparing is null?"":await preparing;while(work is not null)await Task.Delay(50);if(copy.Length>0)DiscordShare.Discard(copy);}
            catch(Exception){/* Preparing was cancelled or failed, and already cleaned up after itself. */}
        };
    }
}
