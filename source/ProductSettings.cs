using System.IO;
using System.Text.Json;
using System.Windows.Input;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Flick;
internal sealed class ProductSettings
{
    public bool HudEnabled {get;set;}=true;
    public string HudPosition {get;set;}="Top-Right";
    public string AccentHex {get;set;}=ThemePalette.DefaultAccent;
    public string ThemeVariant {get;set;}="System Default";
    public string? StoragePath {get;set;}
    public List<AudioSourceSetting> AudioSources {get;set;}=new();
    public int Seconds {get;set;}=60;
    public string Profile {get;set;}="Balanced";
    public int FrameRate {get;set;}=60;
    // Screen recording has its own quality and display. They start as a copy of the replay choices.
    public string? RecordProfile {get;set;}
    public int RecordFrameRate {get;set;}=60;
    public string? RecordDisplay {get;set;}
    public string CaptureBackend {get;set;}=WgcCapture.Dxgi;
    public string? CaptureDisplay {get;set;}
    public string Codec {get;set;}="h264";
    public bool Desktop {get;set;}=true;
    public bool Mic {get;set;}=true;
    public string? InputId {get;set;}
    public string PanelShortcut {get;set;}="Alt + Z";
    public string SaveShortcut {get;set;}="Alt + F10";
    public string ScreenshotShortcut {get;set;}="Alt + 0";
    public string QuickShortcut {get;set;}="Alt + F9";
    public string RecordShortcut {get;set;}="Alt + F8";
    // Seconds saved by the quick shortcut. Zero turns it off.
    public int QuickSeconds {get;set;}=30;
    public bool LaunchOnLogin {get;set;}=true;
    public bool AutoResumeReplay {get;set;}
    internal void Normalize(){
        Profile=QualityProfiles.Normalize(Profile);FrameRate=FrameRate==30?30:60;
        CaptureBackend=WgcCapture.Normalize(CaptureBackend);
        if(string.IsNullOrWhiteSpace(CaptureDisplay)||CaptureDisplay.Length>260)CaptureDisplay=null;
        if(RecordProfile is null){RecordProfile=Profile;RecordFrameRate=FrameRate;RecordDisplay=CaptureDisplay;}
        RecordProfile=QualityProfiles.Normalize(RecordProfile);RecordFrameRate=RecordFrameRate==30?30:60;
        if(string.IsNullOrWhiteSpace(RecordDisplay)||RecordDisplay.Length>260)RecordDisplay=null;
        if(HudPosition is not ("Top-Right" or "Top-Left" or "Bottom-Right" or "Bottom-Left"))HudPosition="Top-Right";
        if(!ThemePalette.Variants.Contains(ThemeVariant))ThemeVariant="System Default";
        if(!ThemePalette.ValidHex(AccentHex))AccentHex=ThemePalette.DefaultAccent;
        AudioSources=AudioSourceSetting.Normalize(AudioSources);
        try{if(StoragePath is not null)StoragePath=LocalPaths.Require(StoragePath);}catch{StoragePath=null;}
        Codec="h264"; // Video encoding is automatic; migrate old manual HEVC preferences.
        Seconds=Math.Clamp(Seconds,1,300);
        if(InputId?.Length>2048)InputId=null;
        var used=new HashSet<(uint,uint)>();
        string Unique(string value,string fallback){foreach(string candidate in new[]{value,fallback,"Alt + Z","Alt + F10","Alt + 0","Ctrl + Alt + F12","Ctrl + Shift + F12","Ctrl + Alt + F11","Ctrl + Alt + F10"})try{if(candidate.Length<=64&&used.Add(Shortcut.Parse(candidate)))return candidate;}catch(FormatException){}catch(NullReferenceException){}throw new InvalidOperationException("No valid shortcut available.");}
        PanelShortcut=Unique(PanelShortcut,"Alt + Z");SaveShortcut=Unique(SaveShortcut,"Alt + F10");ScreenshotShortcut=Unique(ScreenshotShortcut,"Alt + 0");QuickShortcut=Unique(QuickShortcut,"Alt + F9");RecordShortcut=Unique(RecordShortcut,"Alt + F8");
        QuickSeconds=Math.Clamp(QuickSeconds,0,300);
    }
    internal static ProductSettings Load(){
        var value=new ProductSettings();try{string file=Path.Combine(ReplayEngine.DataFolder,"preferences.json");if(new FileInfo(file).Length<=65536)value=JsonSerializer.Deserialize<ProductSettings>(File.ReadAllText(file),new JsonSerializerOptions{MaxDepth=16})??value;}catch{}
        value.Normalize();value.ApplySetupChoice();return value;
    }

    // A setup choice is consumed once, so opting out is respected on first launch.
    private void ApplySetupChoice(){
        try{
            using var setup=Registry.CurrentUser.OpenSubKey(@"Software\FLICK\Setup",true);
            if(setup?.GetValue("PendingStartup") is not string choice)return;
            LaunchOnLogin=choice=="1";Save();setup.DeleteValue("PendingStartup",false);
        }catch(IOException){}catch(UnauthorizedAccessException){}catch(System.Security.SecurityException){}
    }
    private static readonly object SaveGate=new();
    internal void Save(){lock(SaveGate){Normalize();Directory.CreateDirectory(ReplayEngine.DataFolder);string path=Path.Combine(ReplayEngine.DataFolder,"preferences.json"),temp=path+".tmp";File.WriteAllText(temp,JsonSerializer.Serialize(this));File.Move(temp,path,true);}}
    internal void ApplyStartup(){using var key=Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");if(LaunchOnLogin)key.SetValue("FLICK","\""+Environment.ProcessPath+"\"");else key.DeleteValue("FLICK",false);
    }
}
internal sealed record AudioChannelSetting(int Index,string? Name);
internal sealed record AudioSourceSetting(string Id,string Title,bool IsInput,AudioChannelSetting[]? Channels=null)
{
    internal const int MaximumLanes=6;
    internal const int MaximumChannels=32;
    internal int LaneCount=>Channels?.Length??1;

    internal static List<AudioSourceSetting> Normalize(IEnumerable<AudioSourceSetting>? settings)
    {
        var result=new List<AudioSourceSetting>();
        int remaining=MaximumLanes;
        foreach(var source in (settings??[]).Where(s=>s is not null&&s.Id is {Length:>0 and <=2048}&&!string.IsNullOrWhiteSpace(s.Id)).DistinctBy(s=>s.Id,StringComparer.OrdinalIgnoreCase))
        {
            if(remaining==0)break;
            var channels=source.IsInput?source.Channels?.Where(c=>c is not null&&c.Index is >=0 and <MaximumChannels)
                .DistinctBy(c=>c.Index).Take(remaining).Select(c=>c with{Name=CleanName(c.Name)}).ToArray():null;
            if(channels is {Length:0})continue;
            var value=source with{Title=CleanName(source.Title)??"Audio",Channels=channels};
            result.Add(value);
            remaining-=value.LaneCount;
        }
        return result;
    }

    private static string? CleanName(string? value)
    {
        string? name=value?.Trim();
        if(string.IsNullOrWhiteSpace(name)||name.Equals(AudioCompatibility.MixTitle,StringComparison.OrdinalIgnoreCase))return null;
        return name.Length<=160?name:name[..160];
    }
}
internal static class Shortcut
{
    internal static (uint Modifiers,uint Key) Parse(string text){
        uint mods=0;Key key=Key.None;
        foreach(string token in text.Split('+',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries)){
            if(token=="0")key=Key.D0;else if(token=="Ctrl")mods|=2;else if(token=="Alt")mods|=1;else if(token=="Shift")mods|=4;
            else if(!Enum.TryParse(token,true,out key))throw new FormatException("Invalid shortcut key.");
        }
        if((mods==0&&(key<Key.F1||key>Key.F24))||key==Key.None||key is Key.LeftAlt or Key.RightAlt or Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift)throw new FormatException("Choose a modifier and a letter or function key.");
        return(mods,(uint)KeyInterop.VirtualKeyFromKey(key));
    }
    internal static string Capture(KeyEventArgs e){
        Key key=e.Key==Key.System?e.SystemKey:e.Key;
        if(key is Key.LeftAlt or Key.RightAlt or Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)return "";
        var mods=Keyboard.Modifiers;if(mods.HasFlag(ModifierKeys.Windows))throw new FormatException("Windows-key combinations are reserved.");var parts=new List<string>();
        if(mods.HasFlag(ModifierKeys.Control))parts.Add("Ctrl");if(mods.HasFlag(ModifierKeys.Alt))parts.Add("Alt");if(mods.HasFlag(ModifierKeys.Shift))parts.Add("Shift");
        parts.Add(key.ToString());string result=string.Join(" + ",parts);Parse(result);return result;
    }
}
