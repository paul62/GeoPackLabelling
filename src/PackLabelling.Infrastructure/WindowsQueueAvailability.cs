using System.ComponentModel;
using System.Runtime.InteropServices;
using PackLabelling.Contracts;
using PackLabelling.Core;

namespace PackLabelling.Infrastructure;

internal static class WindowsQueueAvailability {
    private const uint WorkOffline=0x400,StatusOffline=0x80,StatusNotAvailable=0x1000;
    private const string Method="Очередь Windows";

    public static DeviceProbeResult Read(string name) {
        if(!OperatingSystem.IsWindows())return new(DeviceProbeStatus.ProbeError,Method,Error:"Очередь Windows недоступна на этой ОС.");
        if(!OpenPrinterW(name,out var printer,IntPtr.Zero))return ReadError();
        try {
            GetPrinterW(printer,2,IntPtr.Zero,0,out int needed);
            if(needed<Marshal.SizeOf<PrinterInfo>()||needed>4*1024*1024)return ReadError();
            IntPtr buffer=Marshal.AllocHGlobal(needed);
            try {
                if(!GetPrinterW(printer,2,buffer,needed,out _))return ReadError();
                var info=Marshal.PtrToStructure<PrinterInfo>(buffer);
                if((info.Attributes&WorkOffline)!=0||(info.Status&StatusOffline)!=0)
                    return new(DeviceProbeStatus.Unreachable,Method,Error:"Очередь Windows: автономный режим.");
                if((info.Status&StatusNotAvailable)!=0)
                    return new(DeviceProbeStatus.Unreachable,Method,Error:"Очередь Windows недоступна.");
                return new(DeviceProbeStatus.Reachable,Method,Error:info.Status==0?null:$"0x{info.Status:X8}");
            } finally {Marshal.FreeHGlobal(buffer);}
        } finally {ClosePrinter(printer);}
    }

    private static DeviceProbeResult ReadError()=>new(DeviceProbeStatus.ProbeError,Method,
        Error:new Win32Exception(Marshal.GetLastWin32Error()).Message);

    [StructLayout(LayoutKind.Sequential)]
    private struct PrinterInfo {
        public IntPtr ServerName,PrinterName,ShareName,PortName,DriverName,Comment,Location,DeviceMode,
            SeparatorFile,PrintProcessor,DataType,Parameters,SecurityDescriptor;
        public uint Attributes,Priority,DefaultPriority,StartTime,UntilTime,Status,Jobs,AveragePagesPerMinute;
    }

    [DllImport("winspool.drv",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]private static extern bool OpenPrinterW(string name,out IntPtr printer,IntPtr defaults);
    [DllImport("winspool.drv",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]private static extern bool GetPrinterW(IntPtr printer,uint level,IntPtr info,int size,out int needed);
    [DllImport("winspool.drv",ExactSpelling=true,SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]private static extern bool ClosePrinter(IntPtr printer);
}
