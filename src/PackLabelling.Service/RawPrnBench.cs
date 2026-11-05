using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using PackLabelling.Core;
using PackLabelling.Infrastructure;

namespace PackLabelling.Service;

internal static class RawPrnBench {
    public static async Task<int> RunAsync(string[] args) {
        try {
            var values=new Dictionary<string,string>(StringComparer.Ordinal);bool preview=false;
            for(int i=0;i<args.Length;i++) {
                string key=args[i];if(key=="--print-test")continue;if(key=="--preview-only"){preview=true;continue;}
                if(key is not ("--prn" or "--host" or "--port" or "--transport" or "--output-directory")||i+1>=args.Length)
                    throw new ArgumentException("Готовый PRN: --print-test --prn file.prn --transport Tcp --host IP [--port 9100] [--output-directory path]. Без подстановки полей/перекодировки. --preview-only сохраняет файл без отправки.");
                values.Add(key,args[++i]);
            }
            string Required(string key)=>values.TryGetValue(key,out var v)&&!string.IsNullOrWhiteSpace(v)?v:throw new ArgumentException("Укажите "+key);
            if(Required("--transport")!="Tcp")throw new ArgumentException("Готовый PRN отправляется через Tcp, а не как PNG через WindowsDriver.");
            string host=preview?"":Required("--host");if(!preview)ValidateHost(host);
            int port=9100;if(values.TryGetValue("--port",out var p)&&(!int.TryParse(p,out port)||port is <1 or >65535))throw new ArgumentException("Некорректный порт.");
            byte[] bytes;
            await using(var source=new FileStream(Required("--prn"),FileMode.Open,FileAccess.Read,FileShare.Read)) {
                if(source.Length is <1 or >5*1024*1024)throw new InvalidDataException("PRN должен быть размером от 1 байта до 5 МБ.");
                bytes=new byte[source.Length];await source.ReadExactlyAsync(bytes);
            }
            string directory=Path.GetFullPath(values.GetValueOrDefault("--output-directory","TestPrint"));Directory.CreateDirectory(directory);
            Guid id=Guid.NewGuid();string stem=Path.Combine(directory,"raw-"+id.ToString("N"));
            await using(var file=new FileStream(stem+".prn",FileMode.CreateNew,FileAccess.Write,FileShare.None))await file.WriteAsync(bytes);
            bool sent=false;string? error=null;
            if(!preview)try {
                using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(30));
                await new TcpPrinterTransport(new MarkerOptions{Host=host,Port=port}).SendAsync(bytes,id,deadline.Token);sent=true;
            } catch(Exception ex){error=ex.Message;}
            var report=new{Id=id,Mode="StandaloneRawPrnTest",WindowsAccount=WindowsPrinterCatalog.Account(),PlcConnections=0,SqlConnections=0,Transport="Tcp",Host=host,Port=port,RawPrn=true,
                PreviewOnly=preview,SendsRequested=preview?0:1,CopiesRequested=(int?)null,TransferAccepted=sent,PhysicalPrintConfirmed=false,AutomaticRetry=false,
                Sha256=Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),Bytes=bytes.Length,Error=error,Png=(string?)null};
            await using(var file=new FileStream(stem+".json",FileMode.CreateNew,FileAccess.Write,FileShare.None))await JsonSerializer.SerializeAsync(file,report,new JsonSerializerOptions{WriteIndented=true});
            Console.WriteLine("Отчёт: "+stem+".json");Console.WriteLine("PRN сохранён без изменения байтов. Число копий/команды определяются его содержимым; превью произвольного PRN не строится.");
            if(error is not null){Console.Error.WriteLine("Передача не подтверждена: "+error+" Проверьте принтер перед повтором.");return 1;}
            Console.WriteLine(preview?"Отправка не выполнялась.":"Одна передача PRN выполнена; физическая печать не подтверждалась.");return 0;
        } catch(Exception ex){Console.Error.WriteLine("Пробная PRN-печать: "+ex.Message);return 1;}
    }
    internal static void ValidateHost(string value) {
        if(!IPAddress.TryParse(value,out var ip)||ip.Equals(IPAddress.Any)||ip.Equals(IPAddress.IPv6Any)||ip.Equals(IPAddress.Broadcast)||ip.IsIPv6Multicast||
            ip.AddressFamily==System.Net.Sockets.AddressFamily.InterNetwork&&ip.GetAddressBytes()[0]>=224)
            throw new ArgumentException("Укажите числовой IP-адрес принтера.");
    }
}
