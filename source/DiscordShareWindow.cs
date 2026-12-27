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
        setup.Children.Add(Heading("Connect a Discord channel"));
        setup.Children.Add(Label("Your browser opens Discord. Pick a server and a channel, then click Authorize.",0));
        setup.Children.Add(Label("Nickname (optional), like #clips"));
        var name=new TextBox{MaxLength=60};setup.Children.Add(name);
        setup.Children.Add(Label("FLICK can post in the channel you pick and see your server names. It can't read your messages.",8));

        var sharing=new StackPanel();body.Children.Add(sharing);
        sharing.Children.Add(Label("Send to",4));
        var channels=new ComboBox{DisplayMemberPath=nameof(DiscordChannel.Name)};sharing.Children.Add(channels);
        var links=new StackPanel{Orientation=Orientation.Horizontal};sharing.Children.Add(links);
        var another=Quiet("Add another channel");var remove=Quiet("Remove channel");links.Children.Add(another);links.Children.Add(remove);
        sharing.Children.Add(Label("Message (optional)"));
        var message=new TextBox{MaxLength=DiscordShare.MaximumMessage,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,Height=64,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};sharing.Children.Add(message);
        sharing.Children.Add(Label("Big clips are shrunk to fit Discord. Your original stays the same.",6));

        body.Children.Add(new TextBlock{Text=Path.GetFileName(path),Foreground=ThemePalette.Muted,FontSize=11,TextTrimming=TextTrimming.CharacterEllipsis,Margin=new Thickness(0,8,0,0)});
        var state=Label("",8);state.Foreground=ThemePalette.Foreground;body.Children.Add(state);
        var actions=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,8,0,0)};body.Children.Add(actions);
        var back=new Button{Content="Back"};var close=new Button{Content="Close"};var keep=new Button{Content="Connect Discord"};var send=new Button{Content="Send"};
        foreach(var button in new[]{back,close,keep,send})actions.Children.Add(button);

        CancellationTokenSource? work=null;
        string? compressed=null;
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
        keep.Click+=async(_,_)=>
        {
            Busy(true);state.Text="Finish in your browser…";
            using(work=new CancellationTokenSource())
            {
                try
                {
                    var entry=await DiscordConnect.ConnectAsync(name.Text,work.Token);
                    // Connecting the same place twice gives a new webhook under the same label.
                    saved.RemoveAll(c=>string.Equals(c.Name,entry.Name,StringComparison.OrdinalIgnoreCase));saved.Add(entry);DiscordShare.Save(saved);
                    name.Clear();Busy(false);Refresh(entry);state.Text="Connected. You can send your clip now.";Activate();
                }
                catch(OperationCanceledException){Busy(false);state.Text="Cancelled.";}
                catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException){Busy(false);state.Text=e.Message;}
            }
            work=null;
        };
        remove.Click+=(_,_)=>
        {
            if(channels.SelectedItem is not DiscordChannel channel)return;
            try{saved.Remove(channel);DiscordShare.Save(saved);Refresh(null);state.Text="Channel removed from FLICK.";}
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException){state.Text=e.Message;}
        };
        send.Click+=async(_,_)=>
        {
            if(channels.SelectedItem is not DiscordChannel channel||DiscordShare.Parse(channel.Url) is not {} url)return;
            Busy(true);
            using(work=new CancellationTokenSource())
            {
                try
                {
                    string file=path;
                    if(new FileInfo(path).Length>=DiscordExport.Limit)
                    {
                        if(compressed is null||!File.Exists(compressed))compressed=await DiscordExport.ExportAsync(path,null,new Progress<string>(_=>{if(work is not null)state.Text="Shrinking your clip to fit Discord…";}),work.Token,external:external);
                        // Closed while compressing: nothing will upload the copy, so remove it now.
                        if(!IsLoaded){File.Delete(compressed);return;}
                        file=compressed;
                    }
                    state.Text="Sending to "+channel.Name+"…";
                    using var lease=external&&file==path?null:await ClipFiles.AcquireAsync(file,work.Token);
                    await DiscordShare.SendAsync(url,file,message.Text,work.Token);
                    state.Text="Sent! Check "+channel.Name+" in Discord.";message.Clear();
                }
                catch(OperationCanceledException){state.Text="Cancelled. If it was almost done, check Discord before sending again.";}
                catch(Exception e){state.Text=e.Message;PrivateLog.Write("discord.log","Send failed: "+e.GetType().Name);}
            }
            work=null;Busy(false);
        };
        close.Click+=(_,_)=>{if(work is {} active)active.Cancel();else Close();};
        PreviewKeyDown+=(_,e)=>{if(e.Key==System.Windows.Input.Key.Escape){if(work is {} active)active.Cancel();else Close();e.Handled=true;}};
        Closed+=(_,_)=>
        {
            work?.Cancel();
            // The compressed copy exists only to be uploaded.
            if(compressed is not null)try{File.Delete(compressed);}catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
        };
    }
}
