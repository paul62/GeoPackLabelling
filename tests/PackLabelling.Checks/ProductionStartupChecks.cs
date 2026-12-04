using PackLabelling.Contracts;
using PackLabelling.Core;

internal static class ProductionStartupChecks {
    private static void Check(bool condition,string message){if(!condition)throw new Exception(message);}
    public static Task DefaultsAndConfiguration() {
        var defaults=new EquipmentOptions();
        var state=new RuntimeState(defaults);
        var empty=state.Snapshot();
        Check(!defaults.Simulation&&defaults.InitialProductCode==""&&!empty.Simulation&&empty.Product.Code==""&&!empty.Running,
            "Production defaults exposed simulated SQL or a sample product.");
        Check(!empty.DatabaseConnected&&empty.Problems?.Any(p=>p.Id=="local-sql")==false&&empty.Databases is null,
            "An untested database was reported as ready or failed.");
        state.SetDatabase(false);
        Check(state.Snapshot().Problems?.Count(p=>p.Id=="local-sql")==1,"The first failed SQL probe must notify the operator.");
        state.SetDatabase(true);
        Check(state.Snapshot().Problems?.Any(p=>p.Id=="local-sql")==false,"A recovered SQL connection kept a stale alarm.");
        var options=EquipmentSettingsChecks.Options(simulation:false);
        options.ConnectionString="";
        options.LocalSqlConnectionString="Server=localhost;Database=PackLabelling;Integrated Security=True";
        foreach(var plc in options.Plcs)plc.EndpointUrl="";
        foreach(var marker in options.Markers){marker.Host="";marker.Transport="Tcp";marker.TemplateFile="label.prn";}
        options.Validate(allowUnconfiguredDevices:true);
        bool rejected=false;
        try{options.Validate();}catch(ArgumentException){rejected=true;}
        Check(rejected,"Strict device validation accepted unconfigured connections.");
        options.Plcs[0].EndpointUrl="s7://REPLACE_WITH_IP:102";
        rejected=false;
        try{options.Validate(allowUnconfiguredDevices:true);}catch(ArgumentException){rejected=true;}
        Check(rejected,"Startup configuration accepted a malformed non-empty PLC address.");
        return Task.CompletedTask;
    }
    public static async Task FactoryRetry() {
        var plc=new PlcOptions{Id="configure-plc",Role=PlcRole.RollApplicator,PollMs=50,IoTimeoutMs=100,HeartbeatTimeoutMs=1000};
        var state=new RuntimeState(new EquipmentOptions{Plcs=[plc]});
        int attempts=0;
        using var worker=new PlcWorker(plc,()=>Interlocked.Increment(ref attempts)==1?
            throw new InvalidDataException("PLC endpoint is not configured."):new FakePlc(),state);
        await worker.StartAsync(default);
        try {
            using var timeout=new CancellationTokenSource(4000);
            while(!state.Snapshot().Plcs.Single().CanCommand)await Task.Delay(20,timeout.Token);
            Check(attempts>=2,"An invalid transport factory permanently stopped the worker.");
        } finally {await worker.StopAsync(default);}
    }
}
