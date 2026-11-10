using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection;
using PackLabelling.Contracts;
using PackLabelling.Core;
using PackLabelling.Infrastructure;
using PackLabelling.Service;

// Keep diagnostics, redirected output and stderr independent of the Windows OEM code page.
Console.OutputEncoding=new System.Text.UTF8Encoding(false);
System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);

try {
    using var instance=new Mutex(false,@"Global\PackLabelling.Equipment");
    if(!instance.WaitOne(0))throw new InvalidOperationException("Служба оборудования уже запущена.");
    try { RunServiceAsync(args).GetAwaiter().GetResult(); }
    finally { instance.ReleaseMutex(); }
} catch(Exception ex) {
    Console.Error.WriteLine(ex.Message);
    Environment.ExitCode=1;
}

static async Task RunServiceAsync(string[] args) {
if(args.Contains("--print-test",StringComparer.OrdinalIgnoreCase)) {
    Environment.ExitCode=await PrintBench.RunAsync(args);
    return;
}
bool explicitConfig=args.Contains("--config",StringComparer.Ordinal);
bool diagnostic=args.Contains("--check-connections",StringComparer.OrdinalIgnoreCase)||args.Contains("--probe-plc",StringComparer.OrdinalIgnoreCase);
string config=File.Exists(Path.Combine(AppContext.BaseDirectory,"LocalConfig","appsettings.Local.json"))?"LocalConfig/appsettings.Local.json":"appsettings.json";
for(int i=0;i<args.Length;i++)if(args[i]=="--config"&&i+1<args.Length)config=args[++i];
string path=Path.IsPathRooted(config)?config:Path.Combine(AppContext.BaseDirectory,config);
var registered=diagnostic&&explicitConfig?null:new WindowsRegistrySettings().Read();
var options=registered?.Application??JsonSerializer.Deserialize<EquipmentOptions>(await File.ReadAllTextAsync(path),WireJson.Options)??throw new InvalidDataException("Empty configuration.");
options.Simulation=false;
if(registered is not null) {
    options.LocalSqlConnectionString=registered.LocalDatabase.Build();options.ConnectionString=registered.RemoteDatabase.Build(allowEmpty:true);
} else {
    options.ConnectionString=Environment.GetEnvironmentVariable("PACKLABELLING_SQL_CONNECTION")??options.ConnectionString;
    options.LocalSqlConnectionString=Environment.GetEnvironmentVariable("PACKLABELLING_LOCAL_SQL_CONNECTION")??options.LocalSqlConnectionString;
}
if(args.Contains("--check-connections",StringComparer.OrdinalIgnoreCase)) {
    Environment.ExitCode=await ConnectionProbe.RunAsync(options,args);
    return;
}
if(args.Contains("--probe-plc",StringComparer.OrdinalIgnoreCase)) {
    int index=Array.FindIndex(args,a=>a.Equals("--probe-plc",StringComparison.OrdinalIgnoreCase));
    if(index+1>=args.Length||args[index+1].StartsWith("--"))throw new ArgumentException("Укажите id после --probe-plc.");
    int duration=300;
    int durationIndex=Array.FindIndex(args,a=>a.Equals("--probe-seconds",StringComparison.OrdinalIgnoreCase));
    if(durationIndex>=0&&(durationIndex+1>=args.Length||!int.TryParse(args[durationIndex+1],out duration)))
        throw new ArgumentException("Укажите число секунд после --probe-seconds.");
    await PlcProbe.RunAsync(options,args[index+1],duration);
    return;
}
for(int i=0;i<args.Length;i++) {
    if(args[i]!="--config"||i+1>=args.Length)throw new ArgumentException("Неизвестный параметр запуска: "+args[i]);
    i++;
}

{
    if(string.IsNullOrWhiteSpace(options.LocalSqlConnectionString))throw new InvalidOperationException("Настройте реальную локальную SQL Server Express: Setup-Local-Database.cmd или существующий Service/LocalConfig/appsettings.Local.json.");
    options.ValidateStationIdentity();
    await using var localRepository=new LocalSqlRepository(options.LocalSqlConnectionString,options.StationId,options.CacheMaxAgeHours);
    string? settingsSchemaWarning=null;
    if(localRepository is not null&&(registered?.UseSavedDeviceAddresses??true)) {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try {
            var saved=await localRepository.ReadEquipmentSettingsAsync(deadline.Token);
            if(saved is not null&&(registered?.UseSavedDeviceAddresses??true))EquipmentConnections.Apply(options,saved.Values);
        } catch(EquipmentSettingsSchemaException ex){settingsSchemaWarning=ex.Message;}
    }
    // Saved addresses are authoritative and are applied before transports and workers are created.
    options.Validate(allowUnconfiguredDevices:true);
    var builder=Host.CreateApplicationBuilder(new HostApplicationBuilderSettings{Args=[],ContentRootPath=AppContext.BaseDirectory});
    builder.Services.AddWindowsService(o=>o.ServiceName="PackLabelling.Equipment");
    var markingSettings=new MarkingSettings(Path.Combine(AppContext.BaseDirectory,"LocalConfig","marking-mode.json"));
    var state=new RuntimeState(options,marking:markingSettings.Load(),saveMarking:markingSettings.Save);
    if(options.BatchPolicy.Enabled)_=new BatchCoordinator(options,state);
    var equipmentSettings=new EquipmentSettingsManager(localRepository,options,state);
    if(settingsSchemaWarning is not null)state.Log("Настройки",settingsSchemaWarning,"Обновите схему");
    IProductionRepository repository=new ArticleProductionRepository(localRepository,localRepository,new ErpArticleSource(options.ConnectionString,options.ErpArticles.TableName),options,state);
    IPrintArtifactStore artifacts=localRepository;
    IPreparedPrintRenderer preparing=new MxlPrintRenderer(options,AppContext.BaseDirectory);
    IPrintRenderer renderer=new ArchivedPrintRenderer(preparing,artifacts,state);
    var plcWorkers=options.Plcs.Select(p=>new PlcWorker(p,()=>new S7Transport(p),state)).ToArray();
    var bus=new PlcBus(plcWorkers,state);
    var printers=options.Markers.Select(m=>new PrintWorker(m,m.Transport switch {
            "Ftp"=>new FtpPrinterTransport(m),
            "Tcp"=>new TcpPrinterTransport(m),
            "WindowsDriver"=>new WindowsGdiPrinterTransport(m),
            _=>throw new InvalidDataException("Unknown printer transport.")
        },repository)).ToArray();
    IRollRecoveryStore recoveryStore=localRepository;
    var markers=options.Markers.Select(m=>new MarkerWorker(m,options,state,repository,renderer,printers.Single(p=>p.Id==m.Id),bus,recoveryStore)).ToArray();
    var commands=new OperatorCommands(state,repository,markers,artifacts,options,equipmentSettings,localRepository,bus,recoveryStore,new WindowsPrinterCatalog(),new RegistryApplicationConfigurationStore(new WindowsRegistrySettings()),
        new SelectedArticlePreviewSource(localRepository,new ErpArticleSource(options.ConnectionString,options.ErpArticles.TableName),state,options,AppContext.BaseDirectory));
    var hosted=new List<IHostedService>{new DatabaseWorker(repository,state,options,recoveryStore)};
    hosted.Add(new DeviceAvailabilityWorker(options,state,new NetworkDeviceAvailabilityProbe()));
    if(!string.IsNullOrWhiteSpace(options.ConnectionString))hosted.Add(new DatabaseReplicationWorker(localRepository,new MsSqlRemoteStore(options.ConnectionString,options.ReadLabelFields,options.ErpArticles.Enabled,options.ErpArticles.TableName),options,state));
    hosted.AddRange(plcWorkers);hosted.AddRange(printers);hosted.AddRange(markers);
    hosted.AddRange(PlcAreas.Expand(options.Plcs).Where(p=>p.Role is PlcRole.RollLine or PlcRole.PalletLine or PlcRole.PalletSide2Line).Select(p=>new LineWorker(p,options,state,repository,markers,bus)));
    var pipeServer=new PipeServer(options,commands,state);hosted.Add(pipeServer);
    foreach(var worker in hosted)builder.Services.AddSingleton<IHostedService>(sp=>new GuardedHostedService((BackgroundService)worker,sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<GuardedHostedService>>()));
    state.Log("Система","Служба оборудования запущена. Используется реальная локальная SQL Server. Подтвердите маркировку чекбоксами.","Ожидание");
    using var host=builder.Build();
    pipeServer.ShutdownRequested+=()=>host.Services.GetRequiredService<IHostApplicationLifetime>().StopApplication();
    await host.RunAsync();
}
}





