using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PackLabelling.Contracts;
using PackLabelling.Core;
using PackLabelling.Infrastructure;
using PackLabelling.Service;

// Start before console setup, configuration, SQL and Windows host construction.
using var diagnostics=ServiceDiagnostics.Open(deferFiles:true);
diagnostics.AttachProcessEvents();
try {
    diagnostics.Stage("console-and-encoding");
    try { Console.OutputEncoding=new System.Text.UTF8Encoding(false); }
    catch(Exception ex){diagnostics.Write("WARNING","Console encoding could not be set; continuing with file diagnostics.",ex);}
    System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
    if(args.SequenceEqual(new[]{"--publish-settings-view"})) {
        WindowsRegistrySettings.RequireAdministrator();
        var saved=new WindowsRegistrySettings().Read();
        string config=Path.Combine(AppContext.BaseDirectory,"LocalConfig","appsettings.Local.json");
        if(!File.Exists(config))config=Path.Combine(AppContext.BaseDirectory,"appsettings.json");
        if(saved is null) {
            var options=JsonSerializer.Deserialize<EquipmentOptions>(File.ReadAllText(config),WireJson.Options)
                ??throw new InvalidDataException("Пустые настройки.");
            diagnostics.ConfigureFileLogging(options.ServiceFileLoggingEnabled);
            saved=RegisteredApplicationSettings.From(options);
        } else diagnostics.ConfigureFileLogging(saved.Application.ServiceFileLoggingEnabled);
        WindowsRegistrySettings.PublishPublic(saved);
    } else {
        diagnostics.Stage("single-instance-mutex");
        using var instance=new Mutex(false,@"Global\PackLabelling.Equipment");
        if(!instance.WaitOne(0))throw new InvalidOperationException("Служба оборудования уже запущена.");
        try { RunServiceAsync(args,diagnostics).GetAwaiter().GetResult(); }
        finally { instance.ReleaseMutex(); }
    }
    diagnostics.ResolvePendingFileLogging();
    diagnostics.Write("EXIT","Orderly completion; code="+Environment.ExitCode);
} catch(Exception ex) {
    diagnostics.ResolvePendingFileLogging();
    diagnostics.Failure("Service startup or host failed.",ex);
    Environment.ExitCode=1;
    try {
        string log=diagnostics.FileLoggingEnabled?
            diagnostics.LogPath??"не удалось создать; запустите Collect-Service-Diagnostics.cmd":"отключён в настройках";
        Console.Error.WriteLine(diagnostics.Sanitize(ex.Message)+"\nЖурнал запуска: "+log);
    }
    catch(Exception) { }
}
diagnostics.Write("EXIT","Main completed; code="+Environment.ExitCode);

static async Task RunServiceAsync(string[] args,ServiceDiagnostics diagnostics) {
if(args.Contains("--print-test",StringComparer.OrdinalIgnoreCase)) {
    Environment.ExitCode=await PrintBench.RunAsync(args);
    return;
}
diagnostics.Stage("read-registry-or-file-configuration");
bool explicitConfig=args.Contains("--config",StringComparer.Ordinal);
bool diagnostic=args.Contains("--check-connections",StringComparer.OrdinalIgnoreCase)||args.Contains("--probe-plc",StringComparer.OrdinalIgnoreCase);
string config=File.Exists(Path.Combine(AppContext.BaseDirectory,"LocalConfig","appsettings.Local.json"))?"LocalConfig/appsettings.Local.json":"appsettings.json";
for(int i=0;i<args.Length;i++)if(args[i]=="--config"&&i+1<args.Length)config=args[++i];
string path=Path.IsPathRooted(config)?config:Path.Combine(AppContext.BaseDirectory,config);
var registered=diagnostic&&explicitConfig?null:new WindowsRegistrySettings().Read();
var options=registered?.Application??JsonSerializer.Deserialize<EquipmentOptions>(await File.ReadAllTextAsync(path),WireJson.Options)??throw new InvalidDataException("Empty configuration.");
diagnostics.Protect(options.ConnectionString,options.LocalSqlConnectionString);
diagnostics.ConfigureFileLogging(options.ServiceFileLoggingEnabled);
options.Simulation=false;
foreach(var plc in options.Plcs)plc.PollMs=100;
if(registered is not null) {
    options.LocalSqlConnectionString=registered.LocalDatabase.Build();options.ConnectionString=registered.RemoteDatabase.Build(allowEmpty:true);
} else {
    options.ConnectionString=Environment.GetEnvironmentVariable("PACKLABELLING_SQL_CONNECTION")??options.ConnectionString;
    options.LocalSqlConnectionString=Environment.GetEnvironmentVariable("PACKLABELLING_LOCAL_SQL_CONNECTION")??options.LocalSqlConnectionString;
}
diagnostics.Protect(options.ConnectionString,options.LocalSqlConnectionString);
if(!diagnostic&&WindowsRegistrySettings.IsAdministrator) {
    try {WindowsRegistrySettings.PublishPublic(registered??RegisteredApplicationSettings.From(options));}
    catch(Exception ex){diagnostics.Write("WARNING","Не удалось обновить настройки для просмотра.",ex);}
}
foreach(var marker in options.Markers)if(!string.IsNullOrEmpty(marker.PasswordEnvironment))diagnostics.Protect(Environment.GetEnvironmentVariable(marker.PasswordEnvironment));
if(args.Contains("--check-connections",StringComparer.OrdinalIgnoreCase)) {
    diagnostics.Stage("read-only-connection-check");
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
    diagnostics.Stage("validate-local-database-identity");
    if(string.IsNullOrWhiteSpace(options.LocalSqlConnectionString))throw new InvalidOperationException("Настройте реальную локальную SQL Server Express: Setup-Local-Database.cmd или существующий Service/LocalConfig/appsettings.Local.json.");
    if(registered is not null&&options.StationId=="station-unconfigured") {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        options.StationId=await RegistryApplicationConfigurationStore.ReadStationAsync(options.LocalSqlConnectionString,deadline.Token);
    }
    options.ValidateStationIdentity();
    await using var localRepository=new LocalSqlRepository(options.LocalSqlConnectionString,options.StationId,options.CacheMaxAgeHours,printedRollExport:true);
    string? settingsSchemaWarning=null;
    if(localRepository is not null&&(registered?.UseSavedDeviceAddresses??true)) {
        diagnostics.Stage("read-local-sql-equipment-settings");
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try {
            var saved=await localRepository.ReadEquipmentSettingsAsync(deadline.Token);
            if(saved is not null&&(registered?.UseSavedDeviceAddresses??true))EquipmentConnections.Apply(options,saved.Values);
        } catch(EquipmentSettingsSchemaException ex){settingsSchemaWarning=ex.Message;}
    }
    // Saved addresses are authoritative and are applied before transports and workers are created.
    diagnostics.Stage("validate-equipment-options");
    options.Validate(allowUnconfiguredDevices:true);
    diagnostics.Stage("prepare-shared-template-store");
    TemplateStorage.PrepareShared(options,AppContext.BaseDirectory);
    try { MxlProfileFiles.Migrate(options,TemplateStorage.Resolve(options,AppContext.BaseDirectory)); }
    catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException) {
        Console.Error.WriteLine("Перенос профилей MXL: "+ex.Message);
    }
    var builder=Host.CreateApplicationBuilder(new HostApplicationBuilderSettings{Args=[],ContentRootPath=AppContext.BaseDirectory});
    builder.Logging.AddProvider(diagnostics);
    builder.Services.AddWindowsService(o=>o.ServiceName="PackLabelling.Equipment");
    diagnostics.Stage("load-marking-mode-file");
    var markingSettings=new MarkingSettings(options.StationId,
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),"PackLabelling","State",options.StationId,"marking-mode.json"),
        Path.Combine(AppContext.BaseDirectory,"LocalConfig","marking-mode.json"));
    var state=new RuntimeState(options,marking:markingSettings.Load(),saveMarking:markingSettings.Save);
    if(options.BatchPolicy.Enabled)_=new BatchCoordinator(options,state);
    var equipmentSettings=new EquipmentSettingsManager(localRepository,options,state);
    if(settingsSchemaWarning is not null)state.Log("Настройки",settingsSchemaWarning,"Обновите схему");
    diagnostics.Stage("construct-equipment-workers");
    var erp=new ErpArticleSource(options.ConnectionString,options.ErpArticles.TableName,
        options.ErpArticles.RollTemplateColumn,options.ErpArticles.PalletTemplateColumn);
    IProductionRepository repository=new ArticleProductionRepository(localRepository,localRepository,erp,options,state);
    IPrintArtifactStore artifacts=localRepository;
    IPreparedPrintRenderer preparing=new MxlPrintRenderer(options,AppContext.BaseDirectory);
    IPrintRenderer renderer=new ArchivedPrintRenderer(preparing,artifacts,state);
    var plcWorkers=options.Plcs.Select(p=>new PlcWorker(p,()=>new S7Transport(p,trace:state.PlcTrace,snapshotRead:state.ObservePlcDb),state)).ToArray();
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
        new SelectedArticlePreviewSource(localRepository,erp,state,options,AppContext.BaseDirectory),
        new ArticleTemplateCatalog(options,AppContext.BaseDirectory));
    var hosted=new List<IHostedService>{new DatabaseWorker(repository,state,options,recoveryStore)};
    hosted.Add(new DeviceAvailabilityWorker(options,state,new NetworkDeviceAvailabilityProbe()));
    var printedRolls=string.IsNullOrWhiteSpace(options.ConnectionString)?null:new PrintedRollSync(localRepository,erp,options,state);
    if(printedRolls is not null)hosted.Add(printedRolls);
    hosted.AddRange(plcWorkers);hosted.AddRange(printers);hosted.AddRange(markers);
    hosted.AddRange(PlcAreas.Expand(options.Plcs).Where(p=>p.Role is PlcRole.RollLine or PlcRole.PalletLine or PlcRole.PalletSide2Line).Select(p=>new LineWorker(p,options,state,repository,markers,bus)));
    var pipeServer=new PipeServer(options,commands,state,printedRolls);hosted.Add(pipeServer);
    foreach(var worker in hosted)builder.Services.AddSingleton<IHostedService>(sp=>new GuardedHostedService((BackgroundService)worker,sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<GuardedHostedService>>(),diagnostics));
    state.Log("Система","Служба запущена.","Ожидание");
    diagnostics.Stage("build-windows-host");
    using var host=builder.Build();
    var lifetime=host.Services.GetRequiredService<IHostApplicationLifetime>();
    lifetime.ApplicationStarted.Register(()=>diagnostics.Stage("host-started"));
    lifetime.ApplicationStopping.Register(()=>diagnostics.Stage("host-stopping"));
    lifetime.ApplicationStopped.Register(()=>diagnostics.Stage("host-stopped"));
    pipeServer.ShutdownRequested+=()=>host.Services.GetRequiredService<IHostApplicationLifetime>().StopApplication();
    diagnostics.Stage("start-windows-host");
    await host.RunAsync();
}
}





