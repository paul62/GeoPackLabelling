using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PackLabelling.Contracts;
using PackLabelling.Core;
using PackLabelling.Infrastructure;
using PackLabelling.Service;

// CI-only executable. It is never copied to the production ZIP.
Console.OutputEncoding=new System.Text.UTF8Encoding(false);
if(args.Length==2&&args[0]=="--check-diagnostic-worker-failure"){await ServiceDiagnosticFixture.RunAsync(args[1]);return;}
if(args.SequenceEqual(new[]{"--check-admin-settings"})){await WindowsConfigurationChecks.RunAsync();return;}
string serviceDirectory=Path.GetFullPath(args.Single());
var options=JsonSerializer.Deserialize<EquipmentOptions>(await File.ReadAllTextAsync(Path.Combine(serviceDirectory,"appsettings.json")),WireJson.Options)!;
options.Simulation=true;options.InitialProductCode="100241";
options.LocalSqlConnectionString="";options.ConnectionString="";
options.Validate();
using var instance=new Mutex(false,@"Global\PackLabelling.Equipment");
if(!instance.WaitOne(0))throw new InvalidOperationException("An equipment process is already running.");
try {
    var state=new RuntimeState(options);
    var repository=new SimulationRepository();
    var artifacts=new MemoryPrintArtifactStore();
    IPrintRenderer renderer=new ArchivedPrintRenderer(new DemoMxlRenderer(serviceDirectory),artifacts,state);
    var simulated=new Dictionary<string,SimulationPlc>();
    foreach(var p in options.Plcs) {
        var line=p;
        simulated[p.Id]=new(p,options.ApplicatorCycle,()=>options.Markers
            .Where(m=>m.Id==(line.Role==PlcRole.RollLine?MarkerId.Roll:MarkerId.PalletSide1))
            .All(m=>simulated[m.ApplicatorPlcId].Prepared),()=>simulated[options.Markers.Single(m=>m.Id==MarkerId.PalletSide2).ApplicatorPlcId].Prepared,automaticRequests:false);
    }
    var plcs=options.Plcs.Select(p=>new PlcWorker(p,()=>simulated[p.Id],state)).ToArray();
    var bus=new PlcBus(plcs,state);
    var printers=options.Markers.Select(m=>new PrintWorker(m,new SimulationPrinter(simulated[m.ApplicatorPlcId].PrintCompleted),repository)).ToArray();
    var markers=options.Markers.Select(m=>new MarkerWorker(m,options,state,repository,renderer,printers.Single(p=>p.Id==m.Id),bus,repository)).ToArray();
    var settings=new EquipmentSettingsManager(null,options,state);
    var commands=new OperatorCommands(state,repository,markers,artifacts,options,settings,null,bus,repository,new WindowsPrinterCatalog());
    var hosted=new List<IHostedService>{new DatabaseWorker(repository,state,options,repository)};
    hosted.AddRange(plcs);hosted.AddRange(printers);hosted.AddRange(markers);
    hosted.AddRange(PlcAreas.Expand(options.Plcs).Where(p=>p.Role is PlcRole.RollLine or PlcRole.PalletLine or PlcRole.PalletSide2Line).Select(p=>new LineWorker(p,options,state,repository,markers,bus)));
    hosted.Add(new PipeServer(options,commands,state));
    var builder=Host.CreateApplicationBuilder(new HostApplicationBuilderSettings{Args=[],ContentRootPath=serviceDirectory});
    foreach(var worker in hosted)builder.Services.AddSingleton<IHostedService>(worker);
    using var host=builder.Build();
    await host.RunAsync();
} finally {instance.ReleaseMutex();}
