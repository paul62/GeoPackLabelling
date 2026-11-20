using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using SkiaSharp;
using PackLabelling.Core;

namespace PackLabelling.Service;

// This transport renders a single archived PNG through the installed Windows
// GDI printer driver. No printer-language .prn data is generated or sent.
// Configure the media size and orientation in the Windows printer queue FIRST.
internal sealed class WindowsGdiPrinterTransport(MarkerOptions options) : IPrinterTransport {
    public Task SendAsync(byte[] bytes,Guid jobId,CancellationToken ct) {
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException("WindowsDriver works only on Windows.");
        ValidatePngHeader(bytes);
        // GDI/spooler calls can block in the printer driver. A timeout makes the
        // job UN-CERTAIN, never safe for automatic retry (PrintWorker enforces this).
        return Task.Run(async()=>{int spoolerId=Print(bytes,jobId,ct);await WaitForDispatchAsync(spoolerId,jobId,ct);},CancellationToken.None).WaitAsync(ct);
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

    private int Print(byte[] png,Guid jobId,CancellationToken ct) {
        ct.ThrowIfCancellationRequested();
        var (width,height)=ValidatePngHeader(png);
        using var bitmap=SKBitmap.Decode(png)??throw new InvalidDataException("Не удалось декодировать PNG для Windows.");
        if(bitmap.Width!=width||bitmap.Height!=height)throw new InvalidDataException("PNG изменил размеры при декодировании.");
        int stride=checked((width*3+3)&~3);
        var pixels=new byte[checked(stride*height)];
        for(int y=0;y<height;y++) {
            ct.ThrowIfCancellationRequested();
            for(int x=0;x<width;x++) {
                var color=bitmap.GetPixel(x,y);
                if(color.Alpha!=255||color.Red!=color.Green||color.Red!=color.Blue||
                    (color.Red!=0&&color.Red!=255))
                    throw new InvalidDataException("Растр этикетки должен быть чёрно-белым, без сглаживания QR/EAN.");
                byte value=color.Red;
                int i=y*stride+x*3;
                pixels[i]=value;pixels[i+1]=value;pixels[i+2]=value;
            }
        }
        ct.ThrowIfCancellationRequested();
        IntPtr hdc=CreateDCW("WINSPOOL",options.WindowsPrinterName,null,IntPtr.Zero);
        if(hdc==IntPtr.Zero)throw new IOException("Не удалось открыть драйвер/очередь Windows: "+options.WindowsPrinterName,new Win32Exception(Marshal.GetLastWin32Error()));
        bool started=false;
        try {
            int dx=GetDeviceCaps(hdc,88),dy=GetDeviceCaps(hdc,90); // LOGPIXELSX/Y
            int pw=GetDeviceCaps(hdc,110),ph=GetDeviceCaps(hdc,111); // PHYSICALWIDTH/HEIGHT
            int ox=GetDeviceCaps(hdc,112),oy=GetDeviceCaps(hdc,113); // PHYSICALOFFSETX/Y
            if(dx<1||dy<1||pw<1||ph<1||ox<0||oy<0)
                throw new IOException("Windows-драйвер не сообщил размеры и разрешение печати.");
            // The MXL raster already has printer-native DPI. Resampling QR/EAN
            // silently is unsafe; require actual driver resolution and media size.
            if(Math.Abs(dx-options.WindowsDpi)>1||Math.Abs(dy-options.WindowsDpi)>1)
                throw new IOException($"DPI драйвера {dx}x{dy}, ожидается {options.WindowsDpi}. Выберите правильное разрешение очереди.");
            double mediaWidthMm=pw*25.4/dx,mediaHeightMm=ph*25.4/dy;
            double imageWidthMm=width*25.4/options.WindowsDpi,imageHeightMm=height*25.4/options.WindowsDpi;
            if(Math.Abs(mediaWidthMm-imageWidthMm)>1.6||Math.Abs(mediaHeightMm-imageHeightMm)>1.6)
                throw new IOException($"Размер носителя Windows {mediaWidthMm:0.0}x{mediaHeightMm:0.0} мм, макет {imageWidthMm:0.0}x{imageHeightMm:0.0} мм. Настройте бумагу/ориентацию в очереди.");
            var info=new BitmapInfoHeader {
                Size=(uint)Marshal.SizeOf<BitmapInfoHeader>(),Width=width,Height=-height,
                Planes=1,BitCount=24,Compression=0,ImageSize=(uint)pixels.Length
            };
            var doc=new DocInfo {Size=Marshal.SizeOf<DocInfo>(),Name="PackLabelling "+jobId.ToString("N")};
            ct.ThrowIfCancellationRequested();
            int spoolerId=StartDocW(hdc,ref doc);
            if(spoolerId<=0)throw Failure("StartDoc");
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
            return spoolerId;
        } finally {
            if(started)AbortDoc(hdc);
            DeleteDC(hdc);
        }
    }
    private async Task WaitForDispatchAsync(int spoolerId,Guid jobId,CancellationToken ct) {
        if(!OpenPrinterW(options.WindowsPrinterName,out var printer,IntPtr.Zero))throw Failure("OpenPrinter");
        try {
            while(true) {
                ct.ThrowIfCancellationRequested();
                // A retired spooler job still needs confirmation from the PLC sensor.
                bool found=GetJobW(printer,(uint)spoolerId,1,IntPtr.Zero,0,out uint size);
                int error=Marshal.GetLastWin32Error();
                if(!found&&error is 87 or 1168)return;
                if((!found&&error!=122)||size==0||size>1024*1024)throw Failure("GetJob");
                IntPtr data=Marshal.AllocHGlobal((int)size);
                try {
                    if(!GetJobW(printer,(uint)spoolerId,1,data,size,out _)){
                        if(Marshal.GetLastWin32Error() is 87 or 1168)return;
                        throw Failure("GetJob");
                    }
                    var info=Marshal.PtrToStructure<JobInfo>(data);
                    if(Marshal.PtrToStringUni(info.Document)!="PackLabelling "+jobId.ToString("N"))
                        throw new IOException("Очередь вернула другое задание.");
                    if((info.Status&0x767u)!=0)throw new IOException(SpoolerError(info.Status));
                    if((info.Status&0x1080u)!=0)return;
                } finally {Marshal.FreeHGlobal(data);}
                await Task.Delay(100,ct);
            }
        } finally {ClosePrinter(printer);}
    }
    private static string SpoolerError(uint status)=>(status&0x40u)!=0?"В принтере нет этикеток.":
        (status&0x20u)!=0?"Принтер недоступен.":(status&1u)!=0?"Печать приостановлена.":
        (status&0x104u)!=0?"Задание удалено из очереди.":"Ошибка очереди печати.";

    [StructLayout(LayoutKind.Sequential)]
    private struct JobInfo {
        public uint Id;
        public IntPtr Printer,Machine,User,Document,DataType,StatusText;
        public uint Status;
    }
    [DllImport("winspool.drv",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]private static extern bool OpenPrinterW(string name,out IntPtr printer,IntPtr defaults);
    [DllImport("winspool.drv",ExactSpelling=true,SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]private static extern bool GetJobW(IntPtr printer,uint id,uint level,IntPtr data,uint size,out uint needed);
    [DllImport("winspool.drv",ExactSpelling=true,SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]private static extern bool ClosePrinter(IntPtr printer);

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
