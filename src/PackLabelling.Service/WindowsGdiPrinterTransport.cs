using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using SkiaSharp;
using PackLabelling.Contracts;
using PackLabelling.Core;
using PackLabelling.Infrastructure;
using PackLabelling.Labels;
using System.Drawing;

namespace PackLabelling.Service;

// This transport renders a single archived PNG through the installed Windows
// GDI printer driver. No printer-language .prn data is generated or sent.
// An explicit form changes only the media of this job.
internal sealed class WindowsGdiPrinterTransport(MarkerOptions options) : IPrinterTransport {
    public Task SendAsync(byte[] bytes,Guid jobId,CancellationToken ct)=>SendAsync(bytes,jobId,null,ct);
    public Task SendAsync(byte[] bytes,Guid jobId,WindowsMediaFormat? media,CancellationToken ct) {
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException("WindowsDriver works only on Windows.");
        ValidatePngHeader(bytes);
        // GDI/spooler calls can block in the printer driver. A timeout makes the
        // job UN-CERTAIN, never safe for automatic retry (PrintWorker enforces this).
        return Task.Run(()=>Print(bytes,jobId,media,ct),CancellationToken.None).WaitAsync(ct);
    }

    private static (int Width,int Height) ValidatePngHeader(byte[] data) {
        if(data is null || data.Length is <24 or >4*1024*1024 ||
            !data.AsSpan(0,8).SequenceEqual(new byte[]{137,80,78,71,13,10,26,10}))
            throw new InvalidDataException("WindowsDriver: ожидался проверенный PNG, а не PRN.");
        int width=BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(16,4));
        int height=BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(20,4));
        if(width<1||height<1||(long)width*height>8_000_000)throw new InvalidDataException("Неверный размер PNG.");
        return (width,height);
    }

    private void Print(byte[] png,Guid jobId,WindowsMediaFormat? media,CancellationToken ct) {
        ct.ThrowIfCancellationRequested();
        var (width,height)=ValidatePngHeader(png);
        using var bitmap=SKBitmap.Decode(png)??throw new InvalidDataException("Не удалось декодировать PNG для Windows.");
        if(bitmap.Width!=width||bitmap.Height!=height)throw new InvalidDataException("PNG изменил размеры при декодировании.");
        int stride=checked((width*3+3)&~3);
        var pixels=new byte[checked(stride*height)];
        int left=width,top=height,right=-1,bottom=-1;
        for(int y=0;y<height;y++) {
            ct.ThrowIfCancellationRequested();
            for(int x=0;x<width;x++) {
                var color=bitmap.GetPixel(x,y);
                if(color.Alpha!=255||color.Red!=color.Green||color.Red!=color.Blue||
                    (color.Red!=0&&color.Red!=255))
                    throw new InvalidDataException("Растр этикетки должен быть чёрно-белым, без сглаживания QR/EAN.");
                byte value=color.Red;
                if(value==0){left=Math.Min(left,x);top=Math.Min(top,y);right=Math.Max(right,x);bottom=Math.Max(bottom,y);}
                int i=y*stride+x*3;
                pixels[i]=value;pixels[i+1]=value;pixels[i+2]=value;
            }
        }
        ct.ThrowIfCancellationRequested();
        IntPtr OpenDeviceContext(IntPtr mode) {
            IntPtr dc=CreateDCW("WINSPOOL",options.WindowsPrinterName,null,mode);
            if(dc==IntPtr.Zero)throw new IOException("Не удалось открыть очередь Windows: "+options.WindowsPrinterName,new Win32Exception(Marshal.GetLastWin32Error()));
            return dc;
        }
        IntPtr hdc=media is null?OpenDeviceContext(IntPtr.Zero):WindowsPrintMedia.WithMedia(options.WindowsPrinterName,media,OpenDeviceContext);
        bool started=false;
        try {
            int dx=GetDeviceCaps(hdc,88),dy=GetDeviceCaps(hdc,90); // LOGPIXELSX/Y
            int pw=GetDeviceCaps(hdc,110),ph=GetDeviceCaps(hdc,111); // PHYSICALWIDTH/HEIGHT
            int ox=GetDeviceCaps(hdc,112),oy=GetDeviceCaps(hdc,113); // PHYSICALOFFSETX/Y
            int printableWidth=GetDeviceCaps(hdc,8),printableHeight=GetDeviceCaps(hdc,10); // HORZRES/VERTRES
            if(dx<1||dy<1||pw<1||ph<1||printableWidth<1||printableHeight<1||ox<0||oy<0)
                throw new IOException("Windows-драйвер не сообщил размеры и разрешение печати.");
            // The MXL raster already has printer-native DPI. Resampling QR/EAN
            // silently is unsafe; require actual driver resolution and media size.
            if(Math.Abs(dx-options.WindowsDpi)>1||Math.Abs(dy-options.WindowsDpi)>1)
                throw new IOException($"DPI драйвера {dx}x{dy}, ожидается {options.WindowsDpi}. Выберите правильное разрешение очереди.");
            double mediaWidthMm=pw*25.4/dx,mediaHeightMm=ph*25.4/dy;
            double imageWidthMm=width*25.4/options.WindowsDpi,imageHeightMm=height*25.4/options.WindowsDpi;
            if(media is not null&&
                !PreviewPrintGeometry.MediaMatches(media.WidthTenthsMm/10.0,media.HeightTenthsMm/10.0,mediaWidthMm,mediaHeightMm)&&
                !PreviewPrintGeometry.MediaMatches(media.HeightTenthsMm/10.0,media.WidthTenthsMm/10.0,mediaWidthMm,mediaHeightMm))
                throw new IOException($"Очередь «{options.WindowsPrinterName}» вернула {mediaWidthMm:0.0} × {mediaHeightMm:0.0} мм для формата «{media.Name}».");
            if(!PreviewPrintGeometry.MediaMatches(imageWidthMm,imageHeightMm,mediaWidthMm,mediaHeightMm))
                throw new IOException($"Очередь «{options.WindowsPrinterName}». Размер носителя Windows {mediaWidthMm:0.0}x{mediaHeightMm:0.0} мм, макет {imageWidthMm:0.0}x{imageHeightMm:0.0} мм. Допуск {PreviewPrintGeometry.MediaTolerancePercent:0}%.");
            if(right>=0){
                var ink=RectangleF.FromLTRB(left*25.4f/dx,top*25.4f/dy,(right+1)*25.4f/dx,(bottom+1)*25.4f/dy);
                var printable=new RectangleF(ox*25.4f/dx,oy*25.4f/dy,printableWidth*25.4f/dx,printableHeight*25.4f/dy);
                if(PreviewPrintGeometry.Clipping(ink,printable,1) is {} clipping)
                    throw new IOException($"{clipping} Носитель {mediaWidthMm:0.##} × {mediaHeightMm:0.##} мм, область {printable.Width:0.##} × {printable.Height:0.##} мм.");
            }
            var info=new BitmapInfoHeader {
                Size=(uint)Marshal.SizeOf<BitmapInfoHeader>(),Width=width,Height=-height,
                Planes=1,BitCount=24,Compression=0,ImageSize=(uint)pixels.Length
            };
            var doc=new DocInfo {Size=Marshal.SizeOf<DocInfo>(),Name="PackLabelling "+jobId.ToString("N")};
            ct.ThrowIfCancellationRequested();
            if(StartDocW(hdc,ref doc)<=0)throw Failure("StartDoc");
            started=true;
            ct.ThrowIfCancellationRequested();
            if(StartPage(hdc)<=0)throw Failure("StartPage");
            // Draw at physical paper origin. Hardware nonprintable margins are
            // represented by PHYSICALOFFSET; never auto-fit or scale barcodes.
            if(SetStretchBltMode(hdc,3)==0)throw Failure("SetStretchBltMode");
            int result=StretchDIBits(hdc,-ox,-oy,width,height,0,0,width,height,pixels,ref info,0,0x00CC0020);
            if(result<=0)throw Failure("StretchDIBits");
            ct.ThrowIfCancellationRequested();
            if(EndPage(hdc)<=0)throw Failure("EndPage");
            ct.ThrowIfCancellationRequested();
            if(EndDoc(hdc)<=0)throw Failure("EndDoc");
            started=false;
            // The job is queued. The applicator sensor confirms the label.
        } finally {
            if(started)AbortDoc(hdc);
            DeleteDC(hdc);
        }
    }
    private static IOException Failure(string operation)=>
        new("Драйвер Windows: "+operation+" завершился ошибкой.",new Win32Exception(Marshal.GetLastWin32Error()));

    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    private struct DocInfo {
        public int Size;
        [MarshalAs(UnmanagedType.LPWStr)] public string Name;
        public IntPtr Output;
        public IntPtr DataType;
        public int Type;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader {
        public uint Size;
        public int Width,Height;
        public ushort Planes,BitCount;
        public uint Compression,ImageSize;
        public int XPelsPerMeter,YPelsPerMeter;
        public uint ColorsUsed,ColorsImportant;
    }
    [DllImport("gdi32.dll",EntryPoint="CreateDCW",CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern IntPtr CreateDCW(string driver,string device,string? output,IntPtr devmode);
    [DllImport("gdi32.dll",SetLastError=true)]
    private static extern int DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll",SetLastError=true)]
    private static extern int GetDeviceCaps(IntPtr dc,int index);
    [DllImport("gdi32.dll",EntryPoint="StartDocW",CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern int StartDocW(IntPtr dc,ref DocInfo info);
    [DllImport("gdi32.dll",SetLastError=true)]
    private static extern int StartPage(IntPtr dc);
    [DllImport("gdi32.dll",SetLastError=true)]
    private static extern int EndPage(IntPtr dc);
    [DllImport("gdi32.dll",SetLastError=true)]
    private static extern int EndDoc(IntPtr dc);
    [DllImport("gdi32.dll",SetLastError=true)]
    private static extern int AbortDoc(IntPtr dc);
    [DllImport("gdi32.dll",SetLastError=true)]
    private static extern int SetStretchBltMode(IntPtr dc,int mode);
    [DllImport("gdi32.dll",SetLastError=true)]
    private static extern int StretchDIBits(IntPtr dc,int xDest,int yDest,int destWidth,int destHeight,
        int xSrc,int ySrc,int srcWidth,int srcHeight,byte[] pixels,ref BitmapInfoHeader info,uint usage,uint rasterOperation);
}
