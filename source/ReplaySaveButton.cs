using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
namespace Flick;
internal sealed class ReplaySaveButton : Button
{
    private readonly TextBlock label=new(){VerticalAlignment=VerticalAlignment.Center,FontWeight=FontWeights.ExtraBold,FontSize=15};
    private readonly Path bolt=Glyph.Icon(Glyph.Bolt,16,true);
    private readonly Border tag;
    private readonly Ellipse ring=new(){Width=16,Height=16,Stroke=ThemePalette.Accent,StrokeThickness=2,StrokeDashArray=new DoubleCollection{8,4},Margin=new Thickness(0,0,9,0),RenderTransformOrigin=new Point(.5,.5),RenderTransform=new RotateTransform(),Visibility=Visibility.Collapsed};
    private readonly TextBlock hint=new(){VerticalAlignment=VerticalAlignment.Center,FontSize=11,FontWeight=FontWeights.SemiBold};
    private readonly Func<string> shortcut;
    private int state;private bool available=true;
    internal ReplaySaveButton(Action save,Func<string> shortcut){this.shortcut=shortcut;SetResourceReference(StyleProperty,typeof(Button));var row=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Center};bolt.Margin=new Thickness(0,0,9,0);tag=new Border{Child=hint,Background=new SolidColorBrush(Color.FromArgb(64,0,0,0)),CornerRadius=new CornerRadius(6),Padding=new Thickness(8,3,8,3),Margin=new Thickness(11,0,0,0),VerticalAlignment=VerticalAlignment.Center};row.Children.Add(ring);row.Children.Add(bolt);row.Children.Add(label);row.Children.Add(tag);Content=row;Click+=(_,_)=>save();IsVisibleChanged+=(_,_)=>Animate();Unloaded+=(_,_)=>((RotateTransform)ring.RenderTransform).BeginAnimation(RotateTransform.AngleProperty,null);SetState(0);}
    internal void SetState(int value){state=value;IsEnabled=available&&value!=1;label.Text=value==1?"Saving Replay...":value==2?"✓ Saved!":"FLICK It";hint.Text=value==0?shortcut():"";tag.Visibility=value==0?Visibility.Visible:Visibility.Collapsed;bolt.Visibility=value==0?Visibility.Visible:Visibility.Collapsed;Effect=available&&value!=1?new DropShadowEffect{Color=ThemePalette.Accent.Color,BlurRadius=22,ShadowDepth=3,Opacity=.6}:null;Background=!available||value==1?ThemePalette.Secondary:ThemePalette.Accent;Foreground=!available||value==1?ThemePalette.Muted:ThemePalette.OnAccent;ring.Visibility=value==1?Visibility.Visible:Visibility.Collapsed;Animate();}
    internal void SetAvailable(bool value){if(available==value)return;available=value;ToolTip=value?null:"Resume replay to save a clip.";SetState(state);}
    private void Animate(){var turn=(RotateTransform)ring.RenderTransform;turn.BeginAnimation(RotateTransform.AngleProperty,null);if(state==1&&IsVisible)turn.BeginAnimation(RotateTransform.AngleProperty,new DoubleAnimation(0,360,TimeSpan.FromMilliseconds(750)){RepeatBehavior=RepeatBehavior.Forever});}
}
