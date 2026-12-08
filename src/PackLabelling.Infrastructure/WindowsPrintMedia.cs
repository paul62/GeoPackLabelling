using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;
using PackLabelling.Contracts;

namespace PackLabelling.Infrastructure;

[SupportedOSPlatform("windows")]
public static class WindowsPrintMedia
{
    private const ushort PaperCodes=2,PaperDimensions=3,PaperNames=16;
    private const uint PaperSizeField=0x2,PaperLengthField=0x4,PaperWidthField=0x8,FormNameField=0x10000;
    private const uint OutputMode=2,InputMode=8;
    private const int FormNameChars=32,CapabilityNameChars=64;

    private sealed record Paper(ushort Code,WindowsMediaFormat Format);

    public static WindowsMediaFormat[] List(string queue)
    {
        using var printer=Open(queue);
        return ReadPapers(queue,ReadPort(printer,queue)).Select(p=>p.Format).Distinct().ToArray();
    }

    public static T WithMedia<T>(string queue,WindowsMediaFormat format,Func<IntPtr,T> useSettings)
    {
        format.Validate();
        using var printer=Open(queue);
        var papers=ReadPapers(queue,ReadPort(printer,queue)).Where(p=>SameDimensions(p.Format,format)).Distinct().ToArray();
        var paper=papers.FirstOrDefault(p=>p.Format.Name.Equals(format.Name,StringComparison.OrdinalIgnoreCase))
            ??(papers.Length==1?papers[0]:null)
            ??throw new IOException($"В очереди «{queue}» нет формата {format}.");

        int size=DocumentPropertiesW(IntPtr.Zero,printer,queue,IntPtr.Zero,IntPtr.Zero,0);
        if(size<Marshal.SizeOf<MediaDeviceMode>()||size>1024*1024)
            throw Failure(queue,"не удалось получить настройки драйвера");
        using var settings=new NativeBuffer(size);
        var pointer=settings.DangerousGetHandle();
        if(DocumentPropertiesW(IntPtr.Zero,printer,queue,pointer,IntPtr.Zero,OutputMode)!=1)
            throw Failure(queue,"не удалось прочитать настройки драйвера");
        var mode=Marshal.PtrToStructure<MediaDeviceMode>(pointer);
        if(mode.Size<Marshal.SizeOf<MediaDeviceMode>()||(long)mode.Size+mode.DriverExtra>size)
            throw new IOException($"Очередь «{queue}» вернула повреждённые настройки драйвера.");

        mode.Fields&=~(PaperSizeField|PaperWidthField|PaperLengthField|FormNameField);
        if(paper.Code!=0)
        {
            mode.Fields|=PaperSizeField;
            mode.PaperSize=unchecked((short)paper.Code);
        }
        if(paper.Format.Name.Length<FormNameChars)
        {
            mode.Fields|=FormNameField;
            mode.FormName=paper.Format.Name;
        }
        if(paper.Code is 0 or >=256)
        {
            // Some driver-defined stocks reuse DMPAPER_USER. Include the
            // chosen registered dimensions alongside their name and index.
            mode.Fields|=PaperWidthField|PaperLengthField;
            mode.PaperWidth=(short)paper.Format.WidthTenthsMm;
            mode.PaperLength=(short)paper.Format.HeightTenthsMm;
        }
        Marshal.StructureToPtr(mode,pointer,false);
        if(DocumentPropertiesW(IntPtr.Zero,printer,queue,pointer,pointer,InputMode|OutputMode)!=1)
            throw Failure(queue,"драйвер не принял формат "+format);
        return useSettings(pointer);
    }

    private static bool SameDimensions(WindowsMediaFormat a,WindowsMediaFormat b)=>
        a.WidthTenthsMm==b.WidthTenthsMm&&a.HeightTenthsMm==b.HeightTenthsMm;

    private static SafePrinter Open(string queue)
    {
        if(OpenPrinterW(queue,out var printer,IntPtr.Zero))return printer;
        int error=Marshal.GetLastWin32Error();
        printer?.Dispose();
        throw new IOException($"Очередь «{queue}» недоступна.",new Win32Exception(error));
    }

    private static string? ReadPort(SafePrinter printer,string queue)
    {
        GetPrinterW(printer,5,IntPtr.Zero,0,out int needed);
        if(needed<2*IntPtr.Size||needed>1024*1024)
            throw Failure(queue,"не удалось получить порт принтера");
        using var buffer=new NativeBuffer(needed);
        if(!GetPrinterW(printer,5,buffer.DangerousGetHandle(),needed,out _))
            throw Failure(queue,"не удалось прочитать порт принтера");
        // PRINTER_INFO_5W begins with pPrinterName and pPortName.
        return Marshal.PtrToStringUni(Marshal.ReadIntPtr(buffer.DangerousGetHandle(),IntPtr.Size))?.Split(',')[0];
    }

    private static Paper[] ReadPapers(string queue,string? port)
    {
        int count=DeviceCapabilitiesW(queue,port,PaperCodes,IntPtr.Zero,IntPtr.Zero);
        if(count==0)return [];
        if(count is <0 or >2048)throw Failure(queue,"не удалось получить форматы носителя");
        using var codes=new NativeBuffer(count*sizeof(ushort));
        using var names=new NativeBuffer(count*CapabilityNameChars*sizeof(char));
        using var dimensions=new NativeBuffer(count*2*sizeof(int));
        if(DeviceCapabilitiesW(queue,port,PaperCodes,codes.DangerousGetHandle(),IntPtr.Zero)!=count||
            DeviceCapabilitiesW(queue,port,PaperNames,names.DangerousGetHandle(),IntPtr.Zero)!=count||
            DeviceCapabilitiesW(queue,port,PaperDimensions,dimensions.DangerousGetHandle(),IntPtr.Zero)!=count)
            throw Failure(queue,"не удалось прочитать форматы носителя");

        var result=new List<Paper>(count);
        for(int i=0;i<count;i++)
        {
            string name=(Marshal.PtrToStringUni(IntPtr.Add(names.DangerousGetHandle(),i*CapabilityNameChars*sizeof(char)),
                CapabilityNameChars)??"").Split('\0')[0].Trim();
            int width=Marshal.ReadInt32(dimensions.DangerousGetHandle(),i*2*sizeof(int));
            int height=Marshal.ReadInt32(dimensions.DangerousGetHandle(),(i*2+1)*sizeof(int));
            if(name.Length==0||name.Any(char.IsControl)||width is <1 or >short.MaxValue||height is <1 or >short.MaxValue)
                continue;
            ushort code=unchecked((ushort)Marshal.ReadInt16(codes.DangerousGetHandle(),i*sizeof(ushort)));
            result.Add(new(code,new(name,width,height)));
        }
        return result.ToArray();
    }

    private static IOException Failure(string queue,string message)=>
        new($"Очередь «{queue}»: {message}.",new Win32Exception(Marshal.GetLastWin32Error()));

    // Public DEVMODEW printer fields through dmFormName. The following
    // public fields and the driver-specific tail stay in the original buffer.
    // Pack=2 keeps the prefix from padding over the next member (dmLogPixels).
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode,Pack=2)]
    private struct MediaDeviceMode
    {
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=FormNameChars)] public string DeviceName;
        public ushort SpecVersion,DriverVersion,Size,DriverExtra;
        public uint Fields;
        public short Orientation,PaperSize,PaperLength,PaperWidth,Scale,Copies,DefaultSource,PrintQuality,
            Color,Duplex,YResolution,TTOption,Collate;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=FormNameChars)] public string FormName;
    }

    private sealed class NativeBuffer : SafeHandleZeroOrMinusOneIsInvalid
    {
        internal NativeBuffer(int size) : base(true)=>SetHandle(Marshal.AllocHGlobal(size));
        protected override bool ReleaseHandle(){Marshal.FreeHGlobal(handle);return true;}
    }

    private sealed class SafePrinter : SafeHandleZeroOrMinusOneIsInvalid
    {
        public SafePrinter() : base(true) { }
        protected override bool ReleaseHandle()=>ClosePrinter(handle);
    }

    [DllImport("winspool.drv",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenPrinterW(string name,out SafePrinter printer,IntPtr defaults);

    [DllImport("winspool.drv",ExactSpelling=true,SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClosePrinter(IntPtr printer);

    [DllImport("winspool.drv",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetPrinterW(SafePrinter printer,uint level,IntPtr buffer,int size,out int needed);

    [DllImport("winspool.drv",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
    private static extern int DeviceCapabilitiesW(string device,string? port,ushort capability,IntPtr result,IntPtr mode);

    [DllImport("winspool.drv",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
    private static extern int DocumentPropertiesW(IntPtr parent,SafePrinter printer,string device,IntPtr output,IntPtr input,uint mode);
}
