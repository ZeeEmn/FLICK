using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Flick;

// Press or drag anywhere on the slider and the dot follows the pointer. The standard slider only drags from
// the dot itself, and a press beside it jumps by LargeChange, which on a 0 to 1 volume means silent or full.
internal static class SliderDrag
{
    internal static double Fraction(double x,double width,double thumb)=>Math.Clamp((x-thumb/2)/Math.Max(1,width-thumb),0,1);

    internal static void Attach(Slider slider,double thumb)
    {
        slider.Background=Brushes.Transparent; // Makes the full height respond, not only the thin line.
        slider.Cursor=Cursors.Hand;
        slider.Focusable=false;
        void Follow(MouseEventArgs e)=>slider.Value=slider.Minimum+(slider.Maximum-slider.Minimum)*Fraction(e.GetPosition(slider).X,slider.ActualWidth,thumb);
        slider.PreviewMouseLeftButtonDown+=(_,e)=>{if(slider.CaptureMouse())Follow(e);e.Handled=true;};
        slider.PreviewMouseMove+=(_,e)=>{if(slider.IsMouseCaptured&&e.LeftButton==MouseButtonState.Pressed)Follow(e);};
        slider.PreviewMouseLeftButtonUp+=(_,e)=>{if(!slider.IsMouseCaptured)return;slider.ReleaseMouseCapture();e.Handled=true;};
    }
}
