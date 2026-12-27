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

        static TextBlock Label(string text,double top=10)=>new(){Text=text,Foreground=ThemePalette.Muted,FontSize=12,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,top,0,4)};
        var body=new StackPanel{Margin=new Thickness(20,12,20,18)};
        var root=new StackPanel();root.Children.Add(Shell.DialogHeader(this,"Send to Discord"));root.Children.Add(body);Content=root;

        body.Children.Add(new TextBlock{Text=Path.GetFileName(path),Foreground=ThemePalette.Muted,TextTrimming=TextTrimming.CharacterEllipsis});
        body.Children.Add(Label("Channel"));
        var channels=new ComboBox{DisplayMemberPath=nameof(DiscordChannel.Name)};body.Children.Add(channels);
        var channelButtons=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,6,0,0)};
        var addToggle=new Button{Content="Add channel"};var remove=new Button{Content="Remove"};channelButtons.Children.Add(addToggle);channelButtons.Children.Add(remove);body.Children.Add(channelButtons);

        var addPanel=new StackPanel{Visibility=Visibility.Collapsed};body.Children.Add(addPanel);
        addPanel.Children.Add(Label("Name it, for example: My server #clips"));
        var name=new TextBox{MaxLength=80};addPanel.Children.Add(name);
        addPanel.Children.Add(Label("Webhook URL. In Discord: Edit Channel, Integrations, Webhooks, New Webhook, Copy Webhook URL. Treat it like a password."));
        var link=new PasswordBox{MaxLength=300,Padding=new Thickness(8,6,8,6),Background=ThemePalette.Secondary,Foreground=ThemePalette.Foreground,BorderBrush=ThemePalette.Divider};addPanel.Children.Add(link);
        var keep=new Button{Content="Save channel",HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,8,0,0)};addPanel.Children.Add(keep);

        body.Children.Add(Label("Message (optional)"));
        var message=new TextBox{MaxLength=DiscordShare.MaximumMessage,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,Height=64,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};body.Children.Add(message);
        var state=Label("Clips over 10 MB are compressed first. Your original stays unchanged.");body.Children.Add(state);
        var actions=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,8,0,0)};body.Children.Add(actions);
        var close=new Button{Content="Close"};var send=new Button{Content="Send"};actions.Children.Add(close);actions.Children.Add(send);

        CancellationTokenSource? work=null;
        string? compressed=null;
        var saved=DiscordShare.Load();
        void Refresh(DiscordChannel? select)
        {
            channels.ItemsSource=null;channels.ItemsSource=saved;channels.SelectedItem=select??saved.FirstOrDefault();
            if(saved.Count==0)addPanel.Visibility=Visibility.Visible;
            send.IsEnabled=remove.IsEnabled=saved.Count>0;
        }
        void Busy(bool busy)
        {
            channels.IsEnabled=addToggle.IsEnabled=keep.IsEnabled=message.IsEnabled=!busy;
            send.IsEnabled=remove.IsEnabled=!busy&&saved.Count>0;
            close.Content=busy?"Cancel":"Close";
        }
        Refresh(null);
        addToggle.Click+=(_,_)=>{addPanel.Visibility=addPanel.IsVisible?Visibility.Collapsed:Visibility.Visible;};
        keep.Click+=async(_,_)=>
        {
            string label=name.Text.Trim();var url=DiscordShare.Parse(link.Password);
            if(label.Length==0){state.Text="Give the channel a name.";return;}
            if(url is null){state.Text="That is not a Discord webhook URL.";return;}
            Busy(true);state.Text="Checking the webhook…";
            using(work=new CancellationTokenSource())
            {
                try
                {
                    await DiscordShare.CheckAsync(url,work.Token);
                    var entry=new DiscordChannel(label,url.ToString());
                    saved.RemoveAll(c=>c.Url==entry.Url||string.Equals(c.Name,label,StringComparison.OrdinalIgnoreCase));saved.Add(entry);DiscordShare.Save(saved);
                    name.Clear();link.Clear();addPanel.Visibility=Visibility.Collapsed;Busy(false);Refresh(entry);state.Text="Channel saved.";
                }
                catch(OperationCanceledException){Busy(false);state.Text="Cancelled.";}
                catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException){Busy(false);state.Text=e.Message;}
            }
            work=null;
        };
        remove.Click+=(_,_)=>
        {
            if(channels.SelectedItem is not DiscordChannel channel)return;
            try{saved.Remove(channel);DiscordShare.Save(saved);Refresh(null);state.Text="Removed from FLICK. The webhook still exists in Discord.";}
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
                        if(compressed is null||!File.Exists(compressed))compressed=await DiscordExport.ExportAsync(path,null,new Progress<string>(text=>{if(work is not null)state.Text=text;}),work.Token,external:external);
                        // Closed while compressing: nothing will upload the copy, so remove it now.
                        if(!IsLoaded){File.Delete(compressed);return;}
                        file=compressed;
                    }
                    state.Text="Uploading to "+channel.Name+"…";
                    using var lease=external&&file==path?null:await ClipFiles.AcquireAsync(file,work.Token);
                    await DiscordShare.SendAsync(url,file,message.Text,work.Token);
                    state.Text="Sent to "+channel.Name+".";message.Clear();
                }
                catch(OperationCanceledException){state.Text="Cancelled. If the upload had nearly finished, check the channel.";}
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
