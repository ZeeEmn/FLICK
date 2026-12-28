using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace Flick;
internal static class ScreenshotCapture
{
    private static readonly SemaphoreSlim Gate=new(1,1);
    internal static async Task<string> SaveAsync(string? display=null)
    {
        if(!await Gate.WaitAsync(0))throw new InvalidOperationException("A screenshot is already saving.");
        string? temp=null;
        try
        {
            string folder=ReplayEngine.SaveFolder;
            Directory.CreateDirectory(folder);
            string name="Screenshot_"+DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss")+"_"+Guid.NewGuid().ToString("N")[..6];
            string final=Path.Combine(folder,name+".png");
            temp=Path.Combine(folder,name+".saving.png");
            string raw=temp+".raw";
            BitmapSource? picture=null;
            try{picture=await CaptureAsync(display,raw).ConfigureAwait(false);}
            catch(Exception e) when(e is IOException or InvalidOperationException or OperationCanceledException){PrivateLog.Write("screenshot.log",e.Message);}
            finally{File.Delete(raw);}
            if(picture is null||IsBlack(picture))
            {
                // The older tool sees the desktop but not most games, so it is only the second choice.
                await ReplayEngine.RunToolAsync("flick-screenshot",display is null?[temp]:[temp,display],TimeSpan.FromSeconds(12)).ConfigureAwait(false);
                using var stream=File.OpenRead(temp);
                picture=new PngBitmapDecoder(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];
                if(IsBlack(picture))throw new IOException("The screen came out black, so no screenshot was saved. Try the game in borderless mode.");
            }
            else
            {
                var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(picture));
                using var stream=File.Create(temp);encoder.Save(stream);
            }
            File.Move(temp,final);
            return final;
        }
        finally
        {
            try{if(temp is not null)File.Delete(temp);}
            catch(IOException){}
            finally{Gate.Release();}
        }
    }

    // One frame from the same desktop source as the replay, which also sees games.
    private static async Task<BitmapSource> CaptureAsync(string? display,string raw)
    {
        var target=DxgiDisplays.Resolve(display);
        await ReplayEngine.RunToolAsync("flick-desktop-capture",[..DesktopCapture.Arguments(target.Width,target.Height,postFilter:"hwdownload,format=bgra",adapterIndex:target.AdapterIndex),
            "-frames:v","1","-c:v","rawvideo","-f","rawvideo","-y",raw],TimeSpan.FromSeconds(6),environment:(DesktopCapture.DisplayEnvironment,target.DeviceName)).ConfigureAwait(false);
        byte[] pixels=await File.ReadAllBytesAsync(raw).ConfigureAwait(false);
        int stride=target.Width*4;
        if(pixels.Length!=stride*target.Height)throw new IOException($"Unexpected screenshot size {pixels.Length}.");
        var picture=BitmapSource.Create(target.Width,target.Height,96,96,PixelFormats.Bgr32,null,pixels,stride);
        picture.Freeze();
        return picture;
    }

    internal static bool IsBlack(BitmapSource picture)
    {
        var view=new FormatConvertedBitmap(picture,PixelFormats.Bgr24,null,0);
        int stride=(view.PixelWidth*3+3)&~3;
        byte[] row=new byte[stride];
        for(int y=0;y<view.PixelHeight;y+=4)
        {
            view.CopyPixels(new System.Windows.Int32Rect(0,y,view.PixelWidth,1),row,stride,0);
            if(row.AsSpan().IndexOfAnyExceptInRange((byte)0,(byte)4)>=0)return false;
        }
        return true;
    }
}
