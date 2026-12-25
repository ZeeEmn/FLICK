using System.Windows;
using System.Windows.Media;
using System.Windows.Data;
using Microsoft.Win32;
namespace Flick;
internal static class ThemePalette
{
    internal const string DefaultAccent="#980234";
    internal static event Action? Changed;
    private sealed class ColorValue : DependencyObject {internal static readonly DependencyProperty ValueProperty=DependencyProperty.Register(nameof(Value),typeof(Color),typeof(ColorValue));public Color Value{get=>(Color)GetValue(ValueProperty);set=>SetValue(ValueProperty,value);}}
    private static readonly Dictionary<SolidColorBrush,ColorValue> colors=new();
    private static SolidColorBrush Make(Color color){var value=new ColorValue{Value=color};var brush=new SolidColorBrush();BindingOperations.SetBinding(brush,SolidColorBrush.ColorProperty,new Binding(nameof(ColorValue.Value)){Source=value});colors.Add(brush,value);return brush;}
    private static void Set(SolidColorBrush brush,Color color)=>colors[brush].Value=color;
    internal static readonly SolidColorBrush Accent=Make(Color.FromRgb(152,2,52)), Surface=Make(Color.FromRgb(7,8,10)), Secondary=Make(Color.FromRgb(27,32,38)), Foreground=Make(Colors.White), Muted=Make(Color.FromRgb(144,154,168)), Line=Make(Color.FromRgb(57,65,77)), OnAccent=Make(Colors.Black);
    internal static readonly SolidColorBrush Divider=Make(Color.FromRgb(38,45,59));
    // Panel sits on Surface; controls (Secondary) sit on Panel.
    internal static readonly SolidColorBrush Panel=Make(Color.FromRgb(27,32,44));
    // The accent made light or dark enough to read as text. Fills always use the exact accent.
    internal static readonly SolidColorBrush AccentText=Make(Color.FromRgb(224,60,115));
    internal static readonly string[] Variants=["System Default","FLICK Slate","Pure Dark Onyx","Light Mode"];
    private sealed record Shades(string Surface,string Panel,string Secondary,string Foreground,string Muted,string Line);
    private static readonly Shades Slate=new("#131A2A","#1B2438","#28334D","#EEF1F7","#9DAAC2","#38455F");
    private static readonly Shades Onyx=new("#07080A","#101216","#1B2026","#F0F3F7","#909AA8","#39414D");
    private static readonly Shades Light=new("#F3F4F6","#FFFFFF","#E4E8EE","#17202B","#526174","#BAC2CE");
    private static double Luminance(Color c){static double Part(byte v){double x=v/255d;return x<=.03928?x/12.92:Math.Pow((x+.055)/1.055,2.4);}return .2126*Part(c.R)+.7152*Part(c.G)+.0722*Part(c.B);}
    private static double Contrast(Color a,Color b){double x=Luminance(a),y=Luminance(b);return (Math.Max(x,y)+.05)/(Math.Min(x,y)+.05);}
    internal static Color Readable(Color accent,Color background)
    {
        // Keeps the hue and strength of the color and changes only its lightness.
        bool dark=Luminance(background)<.18;
        double r=accent.R/255d,g=accent.G/255d,b=accent.B/255d,max=Math.Max(r,Math.Max(g,b)),min=Math.Min(r,Math.Min(g,b));
        double light=(max+min)/2,span=max-min,strength=span==0?0:span/(1-Math.Abs(2*light-1));
        double hue=span==0?0:max==r?((g-b)/span+6)%6:max==g?(b-r)/span+2:(r-g)/span+4;
        Color result=accent;
        while(Contrast(result,background)<4.5&&light is >0 and <1)
        {
            light=Math.Clamp(light+(dark?.01:-.01),0,1);
            double c=(1-Math.Abs(2*light-1))*strength,x=c*(1-Math.Abs(hue%2-1)),m=light-c/2;
            var (red,green,blue)=(int)hue switch{0=>(c,x,0d),1=>(x,c,0d),2=>(0d,c,x),3=>(0d,x,c),4=>(x,0d,c),_=>(c,0d,x)};
            result=Color.FromRgb((byte)Math.Round((red+m)*255),(byte)Math.Round((green+m)*255),(byte)Math.Round((blue+m)*255));
        }
        return result;
    }
    private static bool system;
    private static string lastAccent=DefaultAccent,lastVariant="System Default";
    internal static bool ValidHex(string? text)=>text is not null&&System.Text.RegularExpressions.Regex.IsMatch(text,"^#[0-9a-fA-F]{6}$");
    internal static void Initialize(){if(Application.Current is null)return;foreach(var pair in new[]{("ThemeAccent",Accent),("ThemeSurface",Surface),("ThemeSecondary",Secondary),("ThemeText",Foreground),("ThemeMuted",Muted),("ThemeLine",Line),("ThemeOnAccent",OnAccent),("ThemeDivider",Divider),("ThemePanel",Panel),("ThemeAccentText",AccentText)})Application.Current.Resources[pair.Item1]=pair.Item2;}
    internal static void Apply(string accent,string variant){Initialize();lastAccent=ValidHex(accent)?accent:DefaultAccent;lastVariant=variant;system=variant=="System Default";bool light=variant=="Light Mode";
        if(system)try{using var key=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");light=key?.GetValue("AppsUseLightTheme") is int value&&value!=0;}catch{}
        var shades=light?Light:variant=="Pure Dark Onyx"?Onyx:Slate;
        static Color Parse(string hex)=>(Color)ColorConverter.ConvertFromString(hex);
        Set(Accent,Parse(lastAccent));Set(Surface,Parse(shades.Surface));Set(Panel,Parse(shades.Panel));Set(Secondary,Parse(shades.Secondary));Set(Foreground,Parse(shades.Foreground));Set(Muted,Parse(shades.Muted));Set(Line,Parse(shades.Line));Set(Divider,Parse(shades.Secondary));Set(AccentText,Readable(Parse(lastAccent),Parse(shades.Panel)));
        Set(OnAccent,(.2126*Accent.Color.R+.7152*Accent.Color.G+.0722*Accent.Color.B)>145?Colors.Black:Colors.White);Changed?.Invoke();
    }
    internal static void SystemChanged(){if(system)Apply(lastAccent,lastVariant);}
    internal static Brush Resolve(string color)=>color.ToUpperInvariant() switch{"#C1FF43" or "#293A15"=>Accent,"#07080A"=>Surface,"#F0F3F7" or "#FFFFFF"=>Foreground,"#858F9F" or "#929CA9" or "#959DA9"=>Muted,"#343D48" or "#29313B" or "#303842" or "#485563" or "#333943"=>Line,"#1B2026" or "#151B22" or "#21262C"=>Secondary,_=>(Brush)new BrushConverter().ConvertFromString(color)!};
}
