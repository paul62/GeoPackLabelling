using System.Text.Json;
using Microsoft.Data.SqlClient;
using PackLabelling.Contracts;
using PackLabelling.Core;
using PackLabelling.Infrastructure;

namespace PackLabelling.Service;

internal static class ConnectionProbe {
    private sealed record Check(string Component,bool Passed,bool Skipped,string Message,object? Details=null);
    public static async Task<int> RunAsync(EquipmentOptions options,string[] args) {
        string? plcId=null,plcConfig=null,reportFile=null;
        int seconds=8;bool skipRemote=false,skipPlc=false;
        for(int i=0;i<args.Length;i++) {
            string key=args[i].ToLowerInvariant();
            string Value(){if(i+1>=args.Length||args[i+1].StartsWith("--"))throw new ArgumentException("Нет значения "+key);return args[++i];}
            switch(key) {
                case "--check-connections":break;
                case "--config":Value();break;
                case "--plc-id":plcId=Value();break;
                case "--plc-config":plcConfig=Value();break;
                case "--probe-seconds":
                    if(!int.TryParse(Value(),out seconds)||seconds is <3 or >300)throw new ArgumentException("--probe-seconds: 3..300.");break;
                case "--connection-report":reportFile=Value();break;
                case "--skip-remote":skipRemote=true;break;
                case "--skip-plc":skipPlc=true;break;
                default:throw new ArgumentException("Неизвестный/несовместимый параметр диагностики: "+key);
            }
        }
        if(skipPlc&&(plcId is not null||plcConfig is not null))throw new ArgumentException("--skip-plc несовместим с --plc-id/--plc-config.");
        if(plcConfig is not null) {
            var overlay=JsonSerializer.Deserialize<EquipmentOptions>(await File.ReadAllTextAsync(Path.GetFullPath(plcConfig)),WireJson.Options)
                ??throw new InvalidDataException("Пустая конфигурация ПЛК.");
            options.Plcs=overlay.Plcs;options.OpcUa=overlay.OpcUa;
            // SQL credentials, StationId and ERP table always come from the main protected configuration.
        }
        if(plcId is not null)options.Plcs=[options.Plcs.SingleOrDefault(p=>p.Id==plcId)
            ??throw new ArgumentException("В конфигурации нет ПЛК "+plcId)];
        if(options.Plcs.Count>16||options.Plcs.Select(x=>x.Id).Distinct().Count()!=options.Plcs.Count)
            throw new ArgumentException("Проверьте число и уникальность id ПЛК.");
        string reportPath=Path.GetFullPath(reportFile??("ConnectionReport-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-")+Guid.NewGuid().ToString("N")[..8]+".json"));
        if(File.Exists(reportPath))throw new IOException("Отчёт уже существует; выберите новое имя.");
        var checks=new List<Check>();
        void Add(Check check) {
            checks.Add(check);Console.WriteLine($"{(check.Skipped?"SKIP":check.Passed?"PASS":"FAIL")} {check.Component}: {check.Message}");
        }
        Console.WriteLine("ПРОВЕРКА ПОДКЛЮЧЕНИЙ: чтение SQL/ПЛК. Печать, запись команд, создание БД и инициализация StationId не выполняются.");
        Console.WriteLine("Значение Simulation рабочего приложения не изменяется.");
        using var cancel=new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel=(_,eventArgs)=>{eventArgs.Cancel=true;cancel.Cancel();};
        Console.CancelKeyPress+=onCancel;
        LocalSqlConnectionReport? local=null;
        try {
            try {
                if(string.IsNullOrWhiteSpace(options.LocalSqlConnectionString))throw new ArgumentException("Выполните Setup-Local-Database.cmd и укажите его appsettings.Local.json.");
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel.Token);timeout.CancelAfter(15000);
                local=await SqlConnectionDiagnostics.ReadLocalAsync(options.LocalSqlConnectionString,options.StationId,timeout.Token);
                Add(new("LOCAL_SQL",true,false,$"StationId подтверждён; артикулов {local.ArticleRows}, полей {local.ArticleColumns}.",
                    new{options.StationId,local.ArticleRows,local.ArticleColumns,SettingsRevision=local.Settings?.Revision}));
            } catch(Exception ex) {Add(new("LOCAL_SQL",false,false,SafeMessage(ex,options)));}

            if(skipRemote||string.IsNullOrWhiteSpace(options.ConnectionString))
                Add(new("REMOTE_SQL",true,true,skipRemote?"Пропущено по --skip-remote.":"Удалённая ConnectionString не задана."));
            else try {
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel.Token);timeout.CancelAfter(15000);
                var remote=new MsSqlRemoteStore(options.ConnectionString,options.ReadLabelFields,options.ErpArticles.Enabled,options.ErpArticles.TableName);
                if(!await remote.PingAsync(timeout.Token))throw new InvalidDataException("Не найдена схема источника/marking.StationPrintJobs; проверьте базу и SQL-скрипты.");
                Add(new("REMOTE_SQL",true,false,options.ErpArticles.Enabled?"Доступны ERP "+options.ErpArticles.TableName+" и таблица результатов.":"Доступна схема удалённого производственного учёта."));
            } catch(Exception ex) {Add(new("REMOTE_SQL",false,false,SafeMessage(ex,options)));}

            if(skipPlc)Add(new("PLC",true,true,"Пропущено по --skip-plc."));
            else if(options.Plcs.Count==0)Add(new("OPC_UA",false,false,"Не настроено ни одного ПЛК."));
            else foreach(var plc in options.Plcs) {
                try {
                    cancel.Token.ThrowIfCancellationRequested();
                    bool fromDatabase=false;
                    var saved=local?.Settings?.Values;
                    var address=saved?.Devices.SingleOrDefault(d=>d.Kind==NetworkDeviceKind.Plc&&d.Id==plc.Id);
                    if(address is not null) {
                        var one=new EquipmentOptions{Simulation=false,Plcs=[plc],Markers=[]};
                        EquipmentConnections.Apply(one,new(saved!.LineNumber,[address]));fromDatabase=true;
                    }
                    plc.ValidateConnection();
                    Console.WriteLine(plc.Id+": Protocol="+plc.Protocol+(plc.Protocol=="OpcUa"?"; ExchangeMode="+plc.ExchangeMode:"; native UDT / PUT-GET"));
                    IPlcTransport selected;
                    if(plc.Protocol=="S7")selected=new S7Transport(plc);
                    else {
                        options.OpcUa.Validate();var context=await OpcUaClientContext.CreateAsync(options.OpcUa,cancel.Token);
                        Console.WriteLine("Сертификат клиента: "+context.PublicCertificatePath);
                        selected=new OpcUaTransport(plc,options.OpcUa,context);
                    }
                    await using var transport=selected;
                    var result=await ReadOnlyPlcProbe.RunAsync(transport,plc,TimeSpan.FromSeconds(seconds),cancel.Token,
                        progress:frame=>Console.WriteLine($"{plc.Id}: {frame.Execution}; heartbeat={frame.Heartbeat}; epoch={frame.RunEpoch}; cycle={frame.Cycle}; alarm={(ushort)frame.FaultCode}"));
                    Add(new("PLC:"+plc.Id,result.RunConfirmed,false,
                        result.RunConfirmed?plc.Protocol+" ("+(plc.Protocol=="S7"?"native UDT":plc.ExchangeMode)+") и RUN подтверждены; адрес "+(fromDatabase?"из локальной БД.":"из конфигурации."):
                        plc.Protocol+" читался, но RUN не подтверждён к окончанию проверки.",result));
                } catch(Exception ex) {Add(new("PLC:"+plc.Id,false,false,SafeMessage(ex,options)));}
            }
        } finally {Console.CancelKeyPress-=onCancel;}
        bool passed=!cancel.IsCancellationRequested&&checks.All(x=>x.Passed);
        var report=new{CreatedUtc=DateTimeOffset.UtcNow,ReadOnly=true,CommandsWritten=0,PrinterJobsSent=0,
            Passed=passed,Cancelled=cancel.IsCancellationRequested,ProductionSettingsUnchanged=true,Checks=checks};
        Directory.CreateDirectory(Path.GetDirectoryName(reportPath)!);
        await using(var stream=new FileStream(reportPath,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            await JsonSerializer.SerializeAsync(stream,report,new JsonSerializerOptions{WriteIndented=true});
        Console.WriteLine("Отчёт: "+reportPath);
        Console.WriteLine("Это проверка подключения. Готовность к производству/нанесение не проверялись.");
        return passed?0:1;
    }
    private static string SafeMessage(Exception ex,EquipmentOptions options) {
        string message=ex is OperationCanceledException?"Операция прервана или превышено время ожидания.":ex.Message;
        var secrets=new List<string>();
        foreach(string value in new[]{options.ConnectionString,options.LocalSqlConnectionString}.Where(x=>!string.IsNullOrEmpty(x))) {
            try {string password=new SqlConnectionStringBuilder(value).Password;if(password.Length>0)secrets.Add(password);}catch(ArgumentException) { }
            if(value.Length>0)secrets.Add(value);
        }
        foreach(var plc in options.Plcs)if(plc.PasswordEnvironment is {Length:>0} name&&Environment.GetEnvironmentVariable(name) is {Length:>0} password)secrets.Add(password);
        foreach(string secret in secrets.OrderByDescending(x=>x.Length))message=message.Replace(secret,"[скрыто]",StringComparison.Ordinal);
        return message.Length>2000?message[..2000]:message;
    }
}
