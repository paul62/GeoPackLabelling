using System.ComponentModel;
using System.Runtime.InteropServices;
using PackLabelling.Contracts;
using PackLabelling.Core;

namespace PackLabelling.Infrastructure;

// Read-only spooler query under the equipment service account. Not a physical printer ping.
internal static class WindowsQueueAvailability {
    public static DeviceProbeResult Read(string name) {
        const string method="Очередь Windows";
        if(!OperatingSystem.IsWindows())return new(DeviceProbeStatus.ProbeError,method,Error:"Очередь Windows недоступна на этой ОС.");
        if(!OpenPrinterW(name,out var printer,IntPtr.Zero))return new(DeviceProbeStatus.ProbeError,method,Error:new Win32Exception(Marshal.GetLastWin32Error()).Message);
        try {
            // Opening the same queue used by the transport confirms that it accepts access.
            // A cached driver status is displayed as diagnostic detail only.
            string? detail=GetPrinterW(printer,6,out uint status,4,out _)&&status!=0?$"0x{status:X8}":null;
            return new(DeviceProbeStatus.Reachable,method,Error:detail);
        } finally {ClosePrinter(printer);}
    }
    [DllImport("winspool.drv",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]private static extern bool OpenPrinterW(string name,out IntPtr printer,IntPtr defaults);
    [DllImport("winspool.drv",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]private static extern bool GetPrinterW(IntPtr printer,uint level,out uint status,uint size,out uint needed);
    [DllImport("winspool.drv",ExactSpelling=true,SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]private static extern bool ClosePrinter(IntPtr printer);
}
