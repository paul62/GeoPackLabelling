using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection;
using PackLabelling.Contracts;
using PackLabelling.Core;
using PackLabelling.Infrastructure;
using PackLabelling.Service;

using var instance=new Mutex(false,@"Global\PackLabelling.Equipment");
if(!instance.WaitOne(0))throw new InvalidOperationException("Служба оборудования уже запущена.");
try { RunServiceAsync(args).GetAwaiter().GetResult(); }
finally { instance.ReleaseMutex(); }

static async Task RunServiceAsync(string[] args) {
if(args.Contains("--print-test",StringComparer.OrdinalIgnoreCase)) {
    Environment.ExitCode=await PrintBench.RunAsync(args);
    return;
}
string config="appsettings.json";
for(int i=0;i<args.Length;i++)if(args[i]=="--config"&&i+1<args.Length)config=args[++i];
string path=Path.IsPathRooted(config)?config:Path.Combine(AppContext.BaseDirectory,config);
var options=JsonSerializer.Deserialize<EquipmentOptions>(await File.ReadAllTextAsync(path),WireJson.Options)??throw new InvalidDataException("Empty configuration.");
options.ConnectionString=Environment.GetEnvironmentVariable("PACKLABELLING_SQL_CONNECTION")??options.ConnectionString;
options.LocalSqlConnectionString=Environment.GetEnvironmentVariable("PACKLABELLING_LOCAL_SQL_CONNECTION")??options.LocalSqlConnectionString;
if(args.Contains("--check-connections",StringComparer.OrdinalIgnoreCase)) {
    Environment.ExitCode=await ConnectionProbe.RunAsync(options,args);
    return;
}
if(args.Contains("--probe-plc",StringComparer.OrdinalIgnoreCase)) {
    int index=Array.FindIndex(args,a=>a.Equals("--probe-plc",StringComparison.OrdinalIgnoreCase));
    if(index+1>=args.Length||args[index+1].StartsWith("--"))throw new ArgumentException("Укажите id после --probe-plc.");
    if(args.Contains("--init-opcua",StringComparer.OrdinalIgnoreCase))throw new ArgumentException("Используйте --init-opcua и --probe-plc отдельно.");
    int duration=300;
    int durationIndex=Array.FindIndex(args,a=>a.Equals("--probe-seconds",StringComparison.OrdinalIgnoreCase));
    if(durationIndex>=0&&(durationIndex+1>=args.Length||!int.TryParse(args[durationIndex+1],out duration)))
        throw new ArgumentException("Укажите число секунд после --probe-seconds.");
    await PlcProbe.RunAsync(options,args[index+1],duration);
    return;
}
if(args.Contains("--init-opcua",StringComparer.OrdinalIgnoreCase)) {
    var certificateContext=await OpcUaClientContext.CreateAsync(options.OpcUa,CancellationToken.None);
    Console.WriteLine("OPC UA client certificate: "+certificateContext.PublicCertificatePath);
    return;
}
{
    if(!string.IsNullOrWhiteSpace(options.LocalSqlConnectionString))options.ValidateStationIdentity();
    await using var localRepository=string.IsNullOrWhiteSpace(options.LocalSqlConnectionString)?null:new LocalSqlRepository(options.LocalSqlConnectionString,options.StationId,options.CacheMaxAgeHours);
    string? settingsSchemaWarning=null;
    if(localRepository is not null) {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try {
            var saved=await localRepository.ReadEquipmentSettingsAsync(deadline.Token);
            if(saved is not null)EquipmentConnections.Apply(options,saved.Values);
        } catch(EquipmentSettingsSchemaException ex){settingsSchemaWarning=ex.Message;}
    }
    // Saved addresses are authoritative and are applied before transports and workers are created.
    options.Validate();
    var builder=Host.CreateApplicationBuilder(new HostApplicationBuilderSettings{Args=[],ContentRootPath=AppContext.BaseDirectory});
    builder.Services.AddWindowsService(o=>o.ServiceName="PackLabelling.Equipment");
    var markingSettings=new MarkingSettings(Path.Combine(AppContext.BaseDirectory,"LocalConfig","marking-mode.json"));
    var state=new RuntimeState(options,marking:markingSettings.Load(),saveMarking:markingSettings.Save);
    var equipmentSettings=new EquipmentSettingsManager(localRepository,options,state);
    if(settingsSchemaWarning is not null)state.Log("Настройки",settingsSchemaWarning,"Обновите схему");
    IProductionRepository repository=options.Simulation?new SimulationRepository():localRepository??throw new InvalidOperationException("Локальная SQL Server Express не настроена.");
    if(!options.Simulation && localRepository is not null && options.ErpArticles.Enabled)
        repository=new ArticleProductionRepository(localRepository,localRepository,new ErpArticleSource(options.ConnectionString,options.ErpArticles.TableName),options,state);
    IPrintArtifactStore artifacts=options.Simulation?new MemoryPrintArtifactStore():localRepository!;
    IPreparedPrintRenderer preparing=options.Simulation?new DemoMxlRenderer(AppContext.BaseDirectory):new MxlPrintRenderer(options,AppContext.BaseDirectory);
    IPrintRenderer renderer=new ArchivedPrintRenderer(preparing,artifacts,state);
    var opcUaContext=options.Simulation||!options.Plcs.Any(p=>p.Protocol=="OpcUa")?null:await OpcUaClientContext.CreateAsync(options.OpcUa,CancellationToken.None);
    var simulated=new Dictionary<string,SimulationPlc>();
    if(options.Simulation)foreach(var p in options.Plcs) {
        var line=p;
        simulated[p.Id]=new(p,options.ApplicatorCycle,()=>options.Markers
            .Where(m=>line.Role==PlcRole.RollLine?m.Id==MarkerId.Roll:m.Id!=MarkerId.Roll)
            .All(m=>simulated[m.ApplicatorPlcId].Prepared));
    }
    var plcWorkers=options.Plcs.Select(p=>new PlcWorker(p,
        options.Simulation?()=>simulated[p.Id]:p.Protocol=="S7"?()=>new S7Transport(p):()=>new OpcUaTransport(p,options.OpcUa,opcUaContext!),state)).ToArray();
    var bus=new PlcBus(plcWorkers,state);
    var printers=options.Markers.Select(m=>new PrintWorker(m,options.Simulation?new SimulationPrinter(simulated[m.ApplicatorPlcId].PrintCompleted):
        m.Transport switch {
            "Ftp"=>new FtpPrinterTransport(m),
            "Tcp"=>new TcpPrinterTransport(m),
            "WindowsDriver"=>new WindowsGdiPrinterTransport(m),
            _=>throw new InvalidDataException("Unknown printer transport.")
        },repository)).ToArray();
    var markers=options.Markers.Select(m=>new MarkerWorker(m,options,state,repository,renderer,printers.Single(p=>p.Id==m.Id),bus)).ToArray();
    var commands=new OperatorCommands(state,repository,markers,artifacts,options,equipmentSettings,localRepository,bus,localRepository,new WindowsPrinterCatalog());
    var hosted=new List<IHostedService>{new DatabaseWorker(repository,state,options,localRepository)};
    if(!options.Simulation && localRepository is not null)hosted.Add(new DatabaseReplicationWorker(localRepository,new MsSqlRemoteStore(options.ConnectionString,options.ReadLabelFields,options.ErpArticles.Enabled,options.ErpArticles.TableName),options,state));
    hosted.AddRange(plcWorkers);hosted.AddRange(printers);hosted.AddRange(markers);
    hosted.AddRange(options.Plcs.Where(p=>p.Role is PlcRole.RollLine or PlcRole.PalletLine).Select(p=>new LineWorker(p,options,state,repository,markers,bus)));
    hosted.Add(new PipeServer(options,commands,state));
    foreach(var worker in hosted)builder.Services.AddSingleton<IHostedService>(sp=>new GuardedHostedService((BackgroundService)worker,sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<GuardedHostedService>>()));
    state.Log("Система",options.Simulation?"Запущена имитация оборудования.":"Служба оборудования запущена.","Пауза");
    using var host=builder.Build();
    await host.RunAsync();
}
}




