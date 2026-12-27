using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Flick;

// Lets the user pick a server and channel on Discord's own screen. Discord then hands FLICK a webhook for
// that channel. FLICK is a public OAuth client (PKCE), so there is no secret to ship and no server to run.
internal static class DiscordConnect
{
    private const string ClientId="1586748556675518486";
    internal const string Redirect="http://127.0.0.1:47820/discord";
    internal static string ApiBase="https://discord.com/api";
    internal static Action<Uri> OpenBrowser=url=>Process.Start(new ProcessStartInfo(url.AbsoluteUri){UseShellExecute=true})?.Dispose();
    private static readonly HttpClient Client=new(new SocketsHttpHandler{AllowAutoRedirect=false}){Timeout=TimeSpan.FromSeconds(30),MaxResponseContentBufferSize=1024*1024};

    private static string Base64Url(byte[] data)=>Convert.ToBase64String(data).TrimEnd('=').Replace('+','-').Replace('/','_');

    internal static async Task<DiscordChannel> ConnectAsync(CancellationToken cancellation)
    {
        string state=Base64Url(RandomNumberGenerator.GetBytes(24));
        string verifier=Base64Url(RandomNumberGenerator.GetBytes(48));
        string challenge=Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        using var listener=new HttpListener();
        listener.Prefixes.Add("http://127.0.0.1:47820/");
        try{listener.Start();}
        catch(HttpListenerException){throw new IOException("Another program is in the way. Restart FLICK and try again.");}
        // "guilds" is only used to show the server's name in FLICK's list.
        var authorize=new Uri("https://discord.com/oauth2/authorize?response_type=code&client_id="+ClientId+
            "&scope=webhook.incoming%20guilds&redirect_uri="+Uri.EscapeDataString(Redirect)+
            "&state="+state+"&code_challenge="+challenge+"&code_challenge_method=S256");
        try{OpenBrowser(authorize);}
        catch(Exception e) when(e is System.ComponentModel.Win32Exception or InvalidOperationException){throw new IOException("Couldn't open your browser.");}

        string code=await WaitForCodeAsync(listener,state,cancellation);

        using var form=new FormUrlEncodedContent(new Dictionary<string,string>
        {
            ["client_id"]=ClientId,["grant_type"]="authorization_code",["code"]=code,["redirect_uri"]=Redirect,["code_verifier"]=verifier
        });
        using var token=await ReadAsync(new HttpRequestMessage(HttpMethod.Post,ApiBase+"/oauth2/token"){Content=form},cancellation);
        if(!token.RootElement.TryGetProperty("webhook",out var hook)||hook.ValueKind!=JsonValueKind.Object||
            !hook.TryGetProperty("url",out var link)||DiscordShare.Parse(link.GetString()) is not {} webhook)
            throw new IOException("Discord didn't connect a channel. Try again.");
        string server=await ServerNameAsync(token.RootElement,hook,cancellation);
        await CancelSignInAsync(token.RootElement,webhook,cancellation);
        return new DiscordChannel(server,webhook.AbsoluteUri,
            hook.TryGetProperty("channel_id",out var channel)?channel.GetString():null);
    }

    // The sign-in is only needed to connect, so it is ended at Discord right away. The channel link is separate
    // and keeps working. Never fails the connection, because the channel is already connected by now.
    private static async Task CancelSignInAsync(JsonElement token,Uri webhook,CancellationToken cancellation)
    {
        try
        {
            foreach(string kind in new[]{"refresh_token","access_token"})
            {
                if(!token.TryGetProperty(kind,out var value)||value.ValueKind!=JsonValueKind.String)continue;
                using var form=new FormUrlEncodedContent(new Dictionary<string,string>{["client_id"]=ClientId,["token"]=value.GetString()!,["token_type_hint"]=kind});
                using var response=await Client.PostAsync(ApiBase+"/oauth2/token/revoke",form,cancellation);
                if(!response.IsSuccessStatusCode)PrivateLog.Write("discord.log",$"Ending the sign-in returned {(int)response.StatusCode}.");
            }
            using var check=await Client.GetAsync(new Uri(ApiBase+webhook.AbsolutePath["/api".Length..]),cancellation);
            PrivateLog.Write("discord.log",check.IsSuccessStatusCode?"Sign-in ended; the channel link still works.":$"Sign-in ended, but the channel link returned {(int)check.StatusCode}.");
        }
        catch(Exception e) when(e is HttpRequestException or TaskCanceledException){PrivateLog.Write("discord.log","The sign-in could not be ended; it expires by itself.");}
    }

    private static async Task<string> WaitForCodeAsync(HttpListener listener,string state,CancellationToken cancellation)
    {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromMinutes(5));
        using var stop=deadline.Token.Register(listener.Abort);
        while(true)
        {
            HttpListenerContext context;
            try{context=await listener.GetContextAsync();}
            catch(Exception e) when(e is HttpListenerException or ObjectDisposedException)
            {
                cancellation.ThrowIfCancellationRequested();
                throw new IOException("Discord sign-in timed out. Try again.");
            }
            var query=context.Request.QueryString;
            // Anything without this attempt's random state did not come from our sign-in.
            bool ours=context.Request.Url?.AbsolutePath=="/discord"&&query["state"]==state;
            string? code=ours?query["code"]:null;
            string text=!ours?"Nothing to see here.":code is null?"Nothing was connected. You can close this tab.":"Done. Close this tab and go back to FLICK.";
            byte[] page=Encoding.UTF8.GetBytes("<!doctype html><meta charset=utf-8><title>FLICK</title><body style=\"font:20px sans-serif;background:#141b2b;color:#fff;text-align:center;padding-top:20vh\">"+text);
            try{context.Response.ContentType="text/html; charset=utf-8";await context.Response.OutputStream.WriteAsync(page,cancellation);context.Response.Close();}
            catch(HttpListenerException){}
            if(!ours)continue;
            return code??throw new IOException("You cancelled in Discord, so nothing was connected.");
        }
    }

    private static async Task<string> ServerNameAsync(JsonElement token,JsonElement hook,CancellationToken cancellation)
    {
        try
        {
            string? id=hook.GetProperty("guild_id").GetString();
            using var request=new HttpRequestMessage(HttpMethod.Get,ApiBase+"/users/@me/guilds");
            request.Headers.Authorization=new("Bearer",token.GetProperty("access_token").GetString());
            using var guilds=await ReadAsync(request,cancellation);
            foreach(var guild in guilds.RootElement.EnumerateArray())
                if(guild.GetProperty("id").GetString()==id)return guild.GetProperty("name").GetString()??"Discord server";
        }
        // The channel is connected either way; only its label would be plainer.
        catch(Exception e) when(e is IOException or KeyNotFoundException or InvalidOperationException){}
        return "Discord server";
    }

    private static async Task<JsonDocument> ReadAsync(HttpRequestMessage request,CancellationToken cancellation)
    {
        try
        {
            using(request)
            using(var response=await Client.SendAsync(request,cancellation))
            {
                if(!response.IsSuccessStatusCode)throw new IOException($"Discord couldn't finish connecting (error {(int)response.StatusCode}). Try again.");
                return JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellation));
            }
        }
        catch(HttpRequestException){throw new IOException("Couldn't reach Discord. Check your internet and try again.");}
        catch(JsonException){throw new IOException("Discord sent an unexpected answer. Try again.");}
        catch(OperationCanceledException) when(!cancellation.IsCancellationRequested){throw new IOException("Discord took too long to answer. Try again.");}
    }
}
