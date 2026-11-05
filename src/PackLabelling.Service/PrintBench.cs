using System.Text.Json;
using PackLabelling.Core;
using PackLabelling.Infrastructure;
using PackLabelling.Labels;

namespace PackLabelling.Service;

// Explicit one-copy operator bench action. Never starts the equipment host, SQL or PLC.
internal static class PrintBench {
    public static async Task<int> RunAsync(string[] args) {
        if(args.Contains("--prn",StringComparer.OrdinalIgnoreCase))return await RawPrnBench.RunAsync(args);
        var values=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);bool preview=false,allowSubstitution=false;
        try {
            for(int i=0;i<args.Length;i++) {
                string key=args[i];
                if(key.Equals("--print-test",StringComparison.OrdinalIgnoreCase))continue;
                if(key.Equals("--preview-only",StringComparison.OrdinalIgnoreCase)){preview=true;continue;}
                if(key.Equals("--allow-font-substitution",StringComparison.OrdinalIgnoreCase)){allowSubstitution=true;continue;}
                if(key is not ("--input" or "--profile" or "--data" or "--printer" or "--dpi" or "--output-directory" or "--transport" or "--host" or "--port" or "--language")||i+1==args.Length)
                    throw new ArgumentException("Пробная печать: --print-test --input file.mxl --profile profile.json --data values.json --dpi 203|300|406 [--printer queue | --preview-only] [--output-directory path]. Другие режимы одновременно не запускаются.");
                values.Add(key,args[++i]);
            }
            string Required(string key)=>values.TryGetValue(key,out var value)&&!string.IsNullOrWhiteSpace(value)?value:throw new ArgumentException("Укажите "+key);
            if(!int.TryParse(Required("--dpi"),out int dpi)||dpi is not (203 or 300 or 406))throw new ArgumentException("Укажите реальный DPI принтера: 203, 300 или 406.");
            string transport=values.GetValueOrDefault("--transport","WindowsDriver");
            if(transport is not ("Tcp" or "WindowsDriver"))throw new ArgumentException("Для теста выберите Tcp или WindowsDriver.");
            string queue=preview||transport=="Tcp"?"":Required("--printer");
            string host="";int port=9100;
            if(!preview&&transport=="Tcp") {
                host=Required("--host");RawPrnBench.ValidateHost(host);
                if(values.TryGetValue("--port",out var text)&&(!int.TryParse(text,out port)||port is <1 or >65535))throw new ArgumentException("Некорректный TCP-порт.");
            }
            if(queue.Length>256||queue.Any(char.IsControl))throw new ArgumentException("Некорректное имя очереди.");
            var json=new JsonSerializerOptions{PropertyNameCaseInsensitive=true,WriteIndented=true};
            var document=MxlDocument.Load(await Small(Required("--input"),5*1024*1024));
            var profile=JsonSerializer.Deserialize<LabelProfile>(await Small(Required("--profile"),65536),json)??throw new InvalidDataException("Пустой профиль.");
            profile.Language=transport=="WindowsDriver"?"WindowsDriver":Required("--language");profile.Dpi=dpi;
            profile.AllowFontSubstitution|=allowSubstitution;
            if(transport=="Tcp"&&profile.Language is not ("Fingerprint" or "ZSim"))throw new ArgumentException("Для TCP выберите Fingerprint или ZSim в соответствии с языком принтера.");
            var data=JsonSerializer.Deserialize<Dictionary<string,string>>(await Small(Required("--data"),65536),json)??throw new InvalidDataException("Пустые тестовые данные.");
            var rendered=new MxlConverter().Convert(document,profile,data);
            // LabelConversion.Prn is the transport payload: WindowsDriver deliberately
            // returns the same PNG here so the regular archived-print path can use it.
            if(transport=="WindowsDriver"&&(rendered.Png.Length==0||!rendered.Prn.AsSpan().SequenceEqual(rendered.Png)))
                throw new InvalidDataException("WindowsDriver payload must match its PNG preview.");
            string directory=Path.GetFullPath(values.GetValueOrDefault("--output-directory","TestPrint"));Directory.CreateDirectory(directory);
            Guid id=Guid.NewGuid();string stem=Path.Combine(directory,"test-"+id.ToString("N"));
            await using(var file=new FileStream(stem+".png",FileMode.CreateNew,FileAccess.Write,FileShare.None))await file.WriteAsync(rendered.Png);
            if(transport=="Tcp")await using(var file=new FileStream(stem+".prn",FileMode.CreateNew,FileAccess.Write,FileShare.None))await file.WriteAsync(rendered.Prn);
            bool accepted=false;string? error=null;
            if(!preview)try {
                using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));
                IPrinterTransport sender=transport=="WindowsDriver"?new WindowsGdiPrinterTransport(new MarkerOptions{WindowsPrinterName=queue,WindowsDpi=dpi}):
                    new TcpPrinterTransport(new MarkerOptions{Host=host,Port=port});
                await sender.SendAsync(transport=="WindowsDriver"?rendered.Png:rendered.Prn,id,timeout.Token);
                accepted=true;
            } catch(Exception ex){error=ex.Message;}
            var report=new{Id=id,Mode="StandalonePrintTest",WindowsAccount=WindowsPrinterCatalog.Account(),PlcConnections=0,SqlConnections=0,Transport=transport,Printer=queue,Host=host,Port=port,PreviewOnly=preview,
                CopiesRequested=preview?0:1,TransferAccepted=accepted,SpoolerAccepted=accepted&&transport=="WindowsDriver",PhysicalPrintConfirmed=false,AutomaticRetry=false,
                Dpi=dpi,profile.Language,profile.WidthMm,profile.HeightMm,profile.Rotation,rendered.Warnings,Error=error,Png=Path.GetFileName(stem+".png")};
            await using(var file=new FileStream(stem+".json",FileMode.CreateNew,FileAccess.Write,FileShare.None))await JsonSerializer.SerializeAsync(file,report,json);
            Console.WriteLine("PNG: "+stem+".png");Console.WriteLine("Отчёт: "+stem+".json");
            if(error is not null){Console.Error.WriteLine("Печать не подтверждена: "+error+" Проверьте очередь и принтер перед повтором.");return 1;}
            Console.WriteLine(preview?"Превью подготовлено; печать не запрашивалась.":"Выполнена одна передача. Физический отпечаток и QR/EAN проверьте на принтере.");return 0;
        } catch(Exception ex){Console.Error.WriteLine("Пробная печать: "+ex.Message);return 1;}
    }
    private static async Task<byte[]> Small(string path,int limit) {
        await using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(file.Length>limit)throw new InvalidDataException("Превышен размер файла.");
        byte[] bytes=new byte[file.Length];await file.ReadExactlyAsync(bytes);return bytes;
    }
}
