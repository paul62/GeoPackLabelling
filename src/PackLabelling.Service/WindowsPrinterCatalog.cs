using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using PackLabelling.Contracts;
using PackLabelling.Core;

namespace PackLabelling.Service;

internal sealed class WindowsPrinterCatalog : IWindowsPrinterCatalog {
    private readonly object _gate=new();
    private Task<WindowsPrinterCatalogView>? _pending;
    public async Task<WindowsPrinterCatalogView> ReadAsync(CancellationToken ct) {
        Task<WindowsPrinterCatalogView> pending;
        // A hung native spooler call cannot spawn unlimited enumeration threads.
        lock(_gate){if(_pending is null||_pending.IsCompleted)_pending=Task.Run(Enumerate);pending=_pending;}
        try{return await pending.WaitAsync(TimeSpan.FromSeconds(2),ct);}
        catch(TimeoutException){throw new IOException("Список принтеров службы не получен за 2 секунды. Проверьте службу печати Windows и повторите обновление.");}
    }
    private static WindowsPrinterCatalogView Enumerate() {
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException("Каталог принтеров доступен на Windows.");
        const uint flags=2|4; // local queues plus connections visible to THIS service identity
        bool ok=EnumPrintersW(flags,null,4,IntPtr.Zero,0,out uint needed,out uint returned);
        int error=Marshal.GetLastWin32Error();
        if(!ok&&error!=122)throw new Win32Exception(error,"Не удалось получить очереди принтеров службы.");
        if(needed==0)return new([],Account());
        if(needed>8*1024*1024)throw new IOException("Слишком большой список принтеров Windows.");
        IntPtr buffer=Marshal.AllocHGlobal(checked((int)needed));
        try {
            if(!EnumPrintersW(flags,null,4,buffer,needed,out _,out returned))throw new Win32Exception(Marshal.GetLastWin32Error(),"Не удалось прочитать очереди принтеров службы.");
            int size=Marshal.SizeOf<PrinterInfo4>();if((long)returned*size>needed)throw new IOException("Повреждён список принтеров Windows.");
            var names=new List<string>();
            for(int i=0;i<returned;i++) {
                var value=Marshal.PtrToStructure<PrinterInfo4>(IntPtr.Add(buffer,checked(i*size)));
                string? name=Marshal.PtrToStringUni(value.Name);
                if(!string.IsNullOrWhiteSpace(name))names.Add(name);
            }
            return new(names.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray(),Account());
        } finally {Marshal.FreeHGlobal(buffer);}
    }
    internal static string Account(){using var identity=WindowsIdentity.GetCurrent();return identity.Name;}
    [StructLayout(LayoutKind.Sequential)]private struct PrinterInfo4 {public IntPtr Name;public IntPtr Server;public uint Attributes;}
    [DllImport("winspool.drv",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumPrintersW(uint flags,string? name,uint level,IntPtr buffer,uint length,out uint needed,out uint returned);
}
