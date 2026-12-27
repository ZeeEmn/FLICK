using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Flick;

internal sealed record DiscordChannel(string Name,string Url,string? ChannelId=null)
{
    // Lists and logs show this, so it must never include the secret URL.
    public override string ToString()=>Name;
}

// Sends a clip to a Discord channel through a webhook the user created. A webhook URL works like a
// password, so it is stored encrypted for this Windows account and never written to a log or message.
internal static class DiscordShare
{
    internal const int MaximumMessage=2000;
    internal static string? StoreOverride;
    private static string Store=>StoreOverride??Path.Combine(ReplayEngine.DataFolder,"discord.bin");
    private static readonly HttpClient Client=new(new SocketsHttpHandler{AllowAutoRedirect=false}){Timeout=TimeSpan.FromMinutes(5),MaxResponseContentBufferSize=1024*1024};

    internal static Uri? Parse(string? text)
    {
        if(!Uri.TryCreate(text?.Trim(),UriKind.Absolute,out var url))return null;
        if(url.Scheme!=Uri.UriSchemeHttps||!url.IsDefaultPort||url.UserInfo.Length>0||url.Query.Length>0||url.Fragment.Length>0)return null;
        if(url.Host is not ("discord.com" or "discordapp.com" or "ptb.discord.com" or "canary.discord.com"))return null;
        return Regex.IsMatch(url.AbsolutePath,@"\A/api/webhooks/\d{1,20}/[A-Za-z0-9_-]{20,200}/?\z")?url:null;
    }

    internal static List<DiscordChannel> Load()
    {
        try
        {
            if(!File.Exists(Store))return new();
            byte[] plain=ProtectedData.Unprotect(File.ReadAllBytes(Store),null,DataProtectionScope.CurrentUser);
            return (JsonSerializer.Deserialize<List<DiscordChannel>>(plain)??new()).Where(c=>c is not null&&!string.IsNullOrWhiteSpace(c.Name)&&Parse(c.Url) is not null).ToList();
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or CryptographicException or JsonException){PrivateLog.Write("discord.log","Saved channels could not be read.");return new();}
    }

    // Connecting a channel again replaces it. A different channel with the same label gets a number.
    internal static DiscordChannel Add(List<DiscordChannel> channels,DiscordChannel entry)
    {
        if(entry.ChannelId is not null)channels.RemoveAll(c=>c.ChannelId==entry.ChannelId);
        string label=entry.Name;
        for(int n=2;channels.Any(c=>string.Equals(c.Name,label,StringComparison.OrdinalIgnoreCase));n++)label=entry.Name+" ("+n+")";
        entry=entry with{Name=label};channels.Add(entry);return entry;
    }

    internal static void Save(IReadOnlyList<DiscordChannel> channels)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Store)!);
        byte[] data=ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(channels),null,DataProtectionScope.CurrentUser);
        File.WriteAllBytes(Store+".tmp",data);
        File.Move(Store+".tmp",Store,true);
    }

    // Writes the copy that gets uploaded into a private temporary folder. A saved clip also holds the microphone
    // and desktop audio as separate tracks, so only the first (mixed) track and no file details are sent.
    internal static async Task<string> PrepareAsync(string input,bool external,IProgress<string>? progress,CancellationToken cancellation,long limit=DiscordExport.Limit)
    {
        // Copies left behind if FLICK was closed in the middle of a send.
        foreach(string old in Directory.EnumerateDirectories(Path.GetTempPath(),"FLICK-discord-*"))
            try{if(Directory.GetCreationTimeUtc(old)<DateTime.UtcNow.AddDays(-1))Directory.Delete(old,true);}catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
        string folder=Path.Combine(Path.GetTempPath(),"FLICK-discord-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string output=Path.Combine(folder,Path.GetFileNameWithoutExtension(input)+".mp4");
        try
        {
            if(external)await ReadOnlyVideo.ProbeAsync(input,cancellation);
            if(new FileInfo(input).Length<limit)
            {
                using var lease=external?null:await ClipFiles.AcquireAsync(input,cancellation);
                try
                {
                    await ReplayEngine.RunToolAsync("ffmpeg",["-v","error","-nostdin","-i",input,"-map","0:v:0","-map","0:a:0?","-c","copy",
                        "-map_metadata","-1","-map_chapters","-1","-movflags","+faststart",output],TimeSpan.FromMinutes(2),cancellation);
                    if(new FileInfo(output).Length<limit)return output;
                }
                // Some video formats cannot be copied into MP4; convert those below.
                catch(IOException) when(external){}
                File.Delete(output);
            }
            string compressed=await DiscordExport.ExportAsync(input,null,progress,cancellation,limit,external:external);
            try{File.Move(compressed,output);}
            finally{if(File.Exists(compressed))File.Delete(compressed);}
            return output;
        }
        catch{Discard(output);throw;}
    }

    internal static void Discard(string? prepared)
    {
        if(prepared is null)return;
        try{File.Delete(prepared);Directory.Delete(Path.GetDirectoryName(prepared)!);}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
    }

    // Turns the link off at Discord, so a copy of it can no longer post. True when it no longer works.
    internal static async Task<bool> RevokeAsync(Uri webhook,CancellationToken cancellation=default)
    {
        try
        {
            using var response=await RequestAsync(new HttpRequestMessage(HttpMethod.Delete,webhook),cancellation);
            return response.IsSuccessStatusCode||response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Unauthorized;
        }
        catch(IOException){return false;}
    }

    internal static async Task SendAsync(Uri webhook,string file,string message,CancellationToken cancellation)
    {
        // An empty "parse" list stops a typed @everyone from pinging the whole server.
        string payload=JsonSerializer.Serialize(new{content=message.Length>MaximumMessage?message[..MaximumMessage]:message,allowed_mentions=new{parse=Array.Empty<string>()}});
        using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read);
        var video=new StreamContent(stream);video.Headers.ContentType=new("video/mp4");
        using var form=new MultipartFormDataContent{{new StringContent(payload,System.Text.Encoding.UTF8,"application/json"),"payload_json"},{video,"files[0]",Path.GetFileName(file)}};
        var target=new UriBuilder(webhook){Query="wait=true"}.Uri;
        using var response=await RequestAsync(new HttpRequestMessage(HttpMethod.Post,target){Content=form},cancellation);
        ThrowIfFailed(response);
    }

    private static async Task<HttpResponseMessage> RequestAsync(HttpRequestMessage request,CancellationToken cancellation)
    {
        try{using(request)return await Client.SendAsync(request,cancellation);}
        catch(HttpRequestException){throw new IOException("Couldn't reach Discord. Check your internet and try again.");}
        catch(OperationCanceledException) when(!cancellation.IsCancellationRequested){throw new IOException("Discord took too long to answer. Check the channel before sending again.");}
    }

    private static void ThrowIfFailed(HttpResponseMessage response)
    {
        if(response.IsSuccessStatusCode)return;
        throw new IOException(response.StatusCode switch
        {
            HttpStatusCode.NotFound or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden=>"This channel's link no longer works. Click Reset link to connect it again.",
            HttpStatusCode.RequestEntityTooLarge=>"This clip is too big for that channel.",
            HttpStatusCode.TooManyRequests=>"Discord is busy. Wait a minute and try again.",
            _=>$"Discord had a problem (error {(int)response.StatusCode}). Try again later."
        });
    }
}
