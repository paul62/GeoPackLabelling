using System.Text.Json;
using Microsoft.Data.SqlClient;
using PackLabelling.Contracts;
using PackLabelling.Core;
using PackLabelling.Infrastructure;
using PackLabelling.Labels;

internal static class ApplicationConfigurationChecks {
    private static void Check(bool ok,string message){if(!ok)throw new Exception(message);}
    public static Task SqlParameters() {
        string password="p;word'\" and spaces";
        var fields=new SqlConnectionParameters{Server="sql-host,1444",Database="ERP",Login="label-reader",Password=password,AdditionalParameters="Encrypt=True;TrustServerCertificate=True;Application Name=\"Pack;Line\";Connect Timeout=9"};
        string text=fields.Build();var parsed=new SqlConnectionStringBuilder(text);
        Check(parsed.Password==password&&parsed.ApplicationName=="Pack;Line"&&parsed.ConnectTimeout==9&&text.EndsWith(fields.AdditionalParameters,StringComparison.Ordinal),"SQL extra parameters were not appended intact or password quoting broke.");
        var restored=SqlConnectionParameters.From(text);var round=new SqlConnectionStringBuilder(restored.Build());
        Check(round.Password==password&&round.DataSource==parsed.DataSource&&round.InitialCatalog==parsed.InitialCatalog&&round.ApplicationName==parsed.ApplicationName,"Connection editing lost required fields or extras.");
        foreach(string forbidden in new[]{"Server=other","Database=other","UID=other","PWD=other","Integrated Security=True","Persist Security Info=True","Unexpected Setting=1"}) {
            fields.AdditionalParameters=forbidden;bool rejected=false;try{fields.Build();}catch(ArgumentException){rejected=true;}
            Check(rejected,"An invalid or overriding extra SQL parameter was accepted: "+forbidden);
        }
        Check(new SqlConnectionParameters().Build(allowEmpty:true)=="","Disabled remote SQL required dummy credentials.");
        fields.Authentication="Windows";fields.AdditionalParameters="Encrypt=True";Check(new SqlConnectionStringBuilder(fields.Build()).IntegratedSecurity,"Windows authentication was not applied.");
        return Task.CompletedTask;
    }
    public static Task TypedEditor() {
        var options=EquipmentSettingsChecks.Options();options.ConnectionString="";
        var settings=RegisteredApplicationSettings.From(options);
        settings.Application.MxlProfiles["roll.json"]=JsonSerializer.Serialize(new LabelProfile{Dpi=203,Language="Fingerprint"},WireJson.Options);
        var editor=new ApplicationSettingsEditor(settings){PrinterNames=["PM43 — Рулон"]};
        editor.QrFields=new Dictionary<string,string>{{"QRSiteAddress","test.invalid"},{"QRManufacturer","00"}};
        var rows=editor.Rows();
        var line=rows.Single(r=>r.Path.SequenceEqual(new[]{"application","lineNumber"}));
        Check(line.Group=="ERP и привязки","Line number is not grouped with ERP settings.");
        editor.Set(line,"17");Check(editor.Build().Application.LineNumber==17,"Moving the line number changed its saved parameter.");
        var run=rows.First(r=>r.Path[^1]=="cpuRunCodes");
        var startup=rows.Single(r=>r.Group==run.Group&&r.Path[^1]=="cpuStartupCodes");
        Check(editor.Value(run)=="0x08"&&editor.Value(startup)=="","Old settings did not acquire compatible CPU code defaults.");
        editor.Set(run,"0x12, 8");editor.Set(startup,"5");
        var modes=editor.Build().Application.Plcs[0].S7.ReadCpuModeCodes();
        Check(modes.Run.SetEquals([18,8])&&modes.Stop.SetEquals([3,4])&&modes.Startup.SetEquals([5]),"CPU code edits did not survive serialization.");
        editor.Set(startup,"0x12");
        bool overlapping=false;
        try{editor.Build().Application.Plcs[0].S7.ReadCpuModeCodes();}catch(ArgumentException){overlapping=true;}
        Check(overlapping,"The same code was accepted for two CPU modes.");
        editor.Set(startup,"5");
        Check(rows.Where(r=>r.Path[^1] is "qrRandomLength" or "qrLength").All(r=>r.ReadOnly),"QR derived lengths can be edited.");
        var random=rows.Single(r=>r.Path[^1]=="qrRandomLength");Check(editor.Value(random)=="6","QR random length did not derive from article fields.");editor.Set(random,"999");Check(editor.Value(random)=="6","Read-only QR random length was changed.");
        Check(rows.Where(r=>r.Path[^1] is "transport" or "cpu" or "protocol" or "windowsDpi" or "pictureDpi" or "authentication" or "language" or "rotation").All(r=>r.Choices?.Length>0),"Preset settings became untyped text fields.");
        Check(rows.Where(r=>r.Path[^1]=="password").All(r=>r.Secret)&&rows.All(r=>r.Path[^1] is not ("connectionString" or "localSqlConnectionString")),"Raw credentials were exposed as general setting rows.");
        var queue=rows.First(r=>r.Path[^1]=="windowsPrinterName");Check(queue.Choices!.Contains("PM43 — Рулон"),"Printer queue did not get dropdown choices.");
        var transports=rows.Where(r=>r.Path[^1]=="transport").ToArray();editor.Set(transports[0],"WindowsDriver");
        var dpi=rows.First(r=>r.Path[^1]=="dpi");editor.Set(dpi,"300");
        var pictureDpi=rows.Single(r=>r.Path[^1]=="pictureDpi");Check(editor.Value(pictureDpi)=="120"&&pictureDpi.Choices!.Contains("96"),"Picture density is not independently editable with calibrated defaults.");editor.Set(pictureDpi,"96");
        var qr=rows.Single(r=>r.Path[^1]=="qrErrorCorrection");
        Check(qr.Choices?.Length==4&&!qr.AllowCustom&&editor.Value(qr)=="M — около 15%","QR protection is not a typed dropdown with a compatible default.");
        editor.Set(qr,"H — около 30%");
        var bindings=rows.Single(r=>r.Map&&r.Path[^1]=="unitBindings");editor.Add(bindings,"Roll");var binding=editor.Rows().Single(r=>r.Path[^1]=="Roll"&&r.Path.Contains("unitBindings"));editor.Set(binding,"ProductCode");
        var built=editor.Build();Check(built.Application.Markers[0].Transport=="WindowsDriver"&&built.Application.ErpArticles.UnitBindings["Roll"]=="ProductCode"&&JsonSerializer.Deserialize<LabelProfile>(built.Application.MxlProfiles["roll.json"],WireJson.Options)!.Dpi==300,"Typed edits or dictionary changes did not survive serialization.");
        Check(JsonSerializer.Deserialize<LabelProfile>(built.Application.MxlProfiles["roll.json"],WireJson.Options)!.PictureDpi==96,"Picture density was overwritten with printer DPI.");
        Check(JsonSerializer.Deserialize<LabelProfile>(built.Application.MxlProfiles["roll.json"],WireJson.Options)!.QrErrorCorrection=="H","QR protection did not survive the saved settings round trip.");
        editor.Delete(binding);Check(editor.Build().Application.ErpArticles.UnitBindings.Count==0,"Deleted dictionary binding survived.");
        return Task.CompletedTask;
    }
    public static Task PrinterSettingsWithoutTemplate() {
        var options=EquipmentSettingsChecks.Options(simulation:false);options.ConnectionString="";options.LocalSqlConnectionString="Server=localhost;Database=PackLabelling;User Id=app;Password=fixture-only;TrustServerCertificate=True";
        foreach(var marker in options.Markers){marker.TemplateFile="label.prn";marker.Transport="Tcp";}
        var roll=options.Markers.Single(m=>m.Id==MarkerId.Roll);roll.Transport="WindowsDriver";roll.WindowsPrinterName="PM43";roll.WindowsDpi=300;
        var value=RegisteredApplicationSettings.From(options);
        value.Validate(); // Legacy PRN on the marker does not determine the chosen article's layout.
        roll.TemplateFile="";roll.MxlProfileFile="";
        options.MxlProfiles["roll.json"]=JsonSerializer.Serialize(new LabelProfile{Dpi=203,Language="Fingerprint"},WireJson.Options);
        value.Validate();
        Check(roll.WindowsPrinterName=="PM43"&&options.MxlProfiles.Count==1,"Saving hardware settings lost queues or article profiles.");
        return Task.CompletedTask;
    }
    public static async Task RestartServiceRequiresIdle() {
        var state=new RuntimeState(new EquipmentOptions{Simulation=true});
        var commands=new OperatorCommands(state,new SimulationRepository(),[]);
        Task<UiReply> Restart()=>commands.ExecuteAsync(new(Guid.NewGuid(),CommandKind.RestartEquipmentService),default);
        Check(ApplicationConfigurationPolicy.RequiresAdministrator(CommandKind.RestartEquipmentService),"Service restart lost its administrative permission check.");
        Check(state.TryReserveMarker(MarkerId.Roll),"Could not simulate a running marking job.");
        Check(!(await Restart()).Accepted&&!state.ConfigurationBlocked,"An active marker allowed service shutdown.");
        state.Marker(MarkerId.Roll,view=>view with {Busy=false});
        Check(state.MarkingEnabled(MarkerId.Roll),"The test must restart while marking is enabled and idle.");
        Check((await Restart()).Accepted&&state.ConfigurationBlocked,"An idle service could not be restarted.");
    }
    public static async Task DeferredRestartPreservesActiveJob() {
        var state=new RuntimeState(new EquipmentOptions{Simulation=true});
        var commands=new OperatorCommands(state,new SimulationRepository(),[]);
        Task<UiReply> Request()=>commands.ExecuteAsync(new(Guid.NewGuid(),CommandKind.RestartEquipmentService,DeferRestart:true),default);
        Check(state.TryReserveMarker(MarkerId.Roll),"Could not start a job.");
        Check(!(await Request()).Accepted&&!state.ConfigurationBlocked,"Restart interrupted an active job.");
        Check(!state.TryReserveMarker(MarkerId.PalletSide1)&&state.TryBeginLine(UnitKind.Pallet) is null,
            "A new job started ahead of the settings restart.");
        state.Marker(MarkerId.Roll,v=>v with{Busy=false,CanApply=true});
        Check(!(await Request()).Accepted&&state.TryReserveMarker(MarkerId.Roll,continuePrepared:true),
            "Restart prevented the prepared job from completing.");
        state.Marker(MarkerId.Roll,v=>v with{Busy=false,CanApply=false});
        Check((await Request()).Accepted&&state.ConfigurationBlocked,"Restart was not accepted after job completion.");
    }

}
