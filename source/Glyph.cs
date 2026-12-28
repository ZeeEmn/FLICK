using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Flick;

// Small line icons that take the text colour of the button they sit in.
internal static class Glyph
{
    internal const string Capture="M12,3 A9,9 0 1 0 12.01,3 Z M12,8.5 A3.5,3.5 0 1 0 12.01,8.5 Z";
    internal const string Clips="M3,5 L21,5 L21,19 L3,19 Z M10,9 L15,12 L10,15 Z";
    internal const string Record="M3,7 L15,7 L15,17 L3,17 Z M15,11 L21,8 L21,16 L15,13";
    internal const string Dot="M12,5 A7,7 0 1 0 12.01,5 Z";
    internal const string Stop="M6,6 L18,6 L18,18 L6,18 Z";
    internal const string Settings="M4,7 L13,7 M19,7 L20,7 M4,17 L5,17 M11,17 L20,17 M16,5 A2,2 0 1 0 16.01,5 Z M8,15 A2,2 0 1 0 8.01,15 Z";
    internal const string Pause="M9,5 L9,19 M15,5 L15,19";
    internal const string Play="M8,5 L19,12 L8,19 Z";
    internal const string Bolt="M13,3 L5,14 L11,14 L10,21 L19,9 L13,9 Z";

    internal static Path Icon(string geometry,double size=15,bool filled=false)
    {
        var icon=new Path{Data=Geometry.Parse(geometry),Width=size,Height=size,Stretch=Stretch.Uniform,StrokeThickness=1.8,
            StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,StrokeLineJoin=PenLineJoin.Round,VerticalAlignment=VerticalAlignment.Center};
        var color=new Binding("(TextElement.Foreground)"){RelativeSource=RelativeSource.Self};
        icon.SetBinding(Shape.StrokeProperty,color);
        if(filled)icon.SetBinding(Shape.FillProperty,color);
        return icon;
    }

    internal static StackPanel Labelled(string geometry,string text,bool filled=false)
    {
        var row=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Center};
        row.Children.Add(Icon(geometry,14,filled));
        row.Children.Add(new TextBlock{Text=text,Margin=new Thickness(8,0,0,0),VerticalAlignment=VerticalAlignment.Center});
        return row;
    }

    // A label followed by a small question mark that explains it on hover.
    internal static StackPanel WithHelp(TextBlock label,string help)
    {
        var mark=new Border{Width=15,Height=15,CornerRadius=new CornerRadius(7.5),BorderBrush=ThemePalette.Muted,BorderThickness=new Thickness(1),
            Background=Brushes.Transparent,Margin=new Thickness(6,0,0,0),VerticalAlignment=VerticalAlignment.Center,ToolTip=help,Cursor=System.Windows.Input.Cursors.Help,
            Child=new TextBlock{Text="?",FontSize=9.5,FontWeight=FontWeights.Bold,Foreground=ThemePalette.Muted,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center}};
        ToolTipService.SetInitialShowDelay(mark,150);
        System.Windows.Automation.AutomationProperties.SetHelpText(mark,help);
        var row=new StackPanel{Orientation=Orientation.Horizontal};
        row.Children.Add(label);row.Children.Add(mark);
        return row;
    }
}
