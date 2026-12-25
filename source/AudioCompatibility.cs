using System.Globalization;
namespace Flick;

// A default stereo mix for ordinary players; original lanes stay independently editable.
internal static class AudioCompatibility
{
    internal const string MixTitle="FLICK Mix";
    // The quick search, without the joint-stereo pass, which 192 kbps does not need.
    internal static readonly string[] EncoderArguments=["-c:a","aac","-aac_coder","fast","-aac_ms","0","-b:a","192k","-ar","48000"];
    internal static ClipFiles.AudioTrack[] Editable(IEnumerable<ClipFiles.AudioTrack> tracks){var all=tracks.ToArray();var stems=all.Where(t=>t.Title!=MixTitle).ToArray();return stems.Length>0?stems:all;}
    internal static void AddMix(List<string> args,IReadOnlyList<string> inputs,IReadOnlyList<double>? gains=null){
        if(inputs.Count==0)return;
        var graph=new List<string>();
        AppendMixFilters(graph,inputs,gains);
        args.AddRange(["-filter_complex",string.Join(";",graph),"-map","[flickmix]"]);
    }
    internal static void AppendMixFilters(List<string> graph,IReadOnlyList<string> inputs,IReadOnlyList<double>? gains=null){var labels=new List<string>();
        for(int i=0;i<inputs.Count;i++){string label="flicklane"+i;double gain=gains is null?1:Math.Clamp(gains[i],0,1);graph.Add("["+inputs[i]+"]aformat=sample_rates=48000:channel_layouts=stereo,volume="+gain.ToString("0.######",CultureInfo.InvariantCulture)+"["+label+"]");labels.Add("["+label+"]");}
        graph.Add(string.Concat(labels)+"amix=inputs="+inputs.Count+":duration=longest:dropout_transition=0:normalize=1[flickmix]");
    }
    internal static void Metadata(List<string> args,int ordinal,string title,bool isDefault){args.AddRange(["-metadata:s:a:"+ordinal,"title="+title,"-metadata:s:a:"+ordinal,"handler_name="+title,"-disposition:a:"+ordinal,isDefault?"default":"0"]);}
    internal static void MapSavedAudio(List<string> args,IReadOnlyList<AudioReplay.AudioTrackFile> tracks){
        if(tracks.Count==0)return;
        if(tracks.Count>1){AddMix(args,Enumerable.Range(1,tracks.Count).Select(i=>i+":a:0").ToArray());Metadata(args,0,MixTitle,true);}
        for(int i=0;i<tracks.Count;i++){args.AddRange(["-map",(i+1)+":a:0"]);Metadata(args,i+(tracks.Count>1?1:0),tracks[i].Title,tracks.Count==1);}
        args.AddRange(EncoderArguments);
    }
}
