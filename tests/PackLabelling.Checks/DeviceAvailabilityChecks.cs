using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using PackLabelling.Contracts;
using PackLabelling.Core;
using PackLabelling.Infrastructure;

internal static class DeviceAvailabilityChecks {
    private static void Check(bool ok,string message){if(!ok)throw new Exception(message);}
    private static DeviceAvailabilityView Network(DeviceProbeStatus status)=>new(NetworkDeviceKind.Plc,"plc","127.0.0.1:102","ICMP",status);
    public static Task ClassificationAndPermits() {
        var failed=new PlcView("plc",PlcRole.RollLine,false,DateTimeOffset.MinValue,"S7 invalid response",Availability:Network(DeviceProbeStatus.Unreachable));
        Check(failed.Communication==PlcCommunicationState.NoConnection&&!failed.CanCommand,"A failed ping granted a permit.");
        var protocol=failed with{Availability=Network(DeviceProbeStatus.Reachable)};
        Check(protocol.Communication==PlcCommunicationState.ProtocolError&&!protocol.CanCommand,"An IP response concealed S7 failure or granted RUN.");
        foreach(var pair in new[]{(PlcExecutionState.Running,PlcCommunicationState.Running),(PlcExecutionState.Stopped,PlcCommunicationState.Stopped),(PlcExecutionState.AwaitingHeartbeat,PlcCommunicationState.AwaitingHeartbeat),(PlcExecutionState.HeartbeatLost,PlcCommunicationState.HeartbeatLost)}) {
            var read=failed with{Connected=true,Execution=pair.Item1};
            Check(read.Communication==pair.Item2&&read.CanCommand==(pair.Item1==PlcExecutionState.Running),"A working S7 response was overridden by blocked ICMP.");
        }
        var round=JsonSerializer.Deserialize<PlcView>(JsonSerializer.Serialize(protocol,WireJson.Options),WireJson.Options)!;
        Check(round.Communication==PlcCommunicationState.ProtocolError&&!round.CanCommand,"IPC lost network/protocol classification.");
        var settingsOptions=EquipmentSettingsChecks.Options();settingsOptions.ConnectionString="";
        var editor=new ApplicationSettingsEditor(RegisteredApplicationSettings.From(settingsOptions));
        Check(editor.Rows().Where(r=>r.Path[^1] is "probeMode" or "availabilityMode").All(r=>r.Choices?.Length>=3),"Probe presets became free text.");
        return Task.CompletedTask;
    }
    public static Task ExpiryAndAreas() {
        var options=EquipmentSettingsChecks.Options(false);var clock=new Clock();var state=new RuntimeState(options,clock);
        var p=options.Plcs.Single(p=>p.Role==PlcRole.PalletLine);p.S7.PalletSide2DbNumber=109;
        // Expand before creating state, one network observation for both logical areas.
        state=new RuntimeState(options,clock);var t=DeviceAvailabilityWorker.Targets(options).Single(t=>t.Id==p.Id);
        state.Plc(p.Id,null,error:"S7 failed");state.Availability(t,new(DeviceProbeStatus.Reachable,"ICMP",2));
        var views=state.Snapshot().Plcs;
        Check(views.Single(v=>v.Id==p.Id).Communication==PlcCommunicationState.ProtocolError,"Network/S7 projection failed.");
        Check(views.Single(v=>v.Id==PlcAreas.SecondId(p.Id)).Availability?.Status==DeviceProbeStatus.Reachable,"Second area did not share its physical probe.");
        int entries=state.Snapshot().Journal.Length;state.Availability(t,new(DeviceProbeStatus.Reachable,"ICMP",3));
        Check(state.Snapshot().Journal.Length==entries,"Every poll spammed the journal.");
        clock.Utc=clock.Utc.AddSeconds(11);
        Check(state.Snapshot().Plcs.Single(v=>v.Id==p.Id).Availability?.Status==DeviceProbeStatus.Unknown,"A forward clock gap kept old network success alive.");
        state.Availability(t,new(DeviceProbeStatus.Reachable,"ICMP"));clock.Ticks+=TimeSpan.FromSeconds(11).Ticks;clock.Utc=clock.Utc.AddDays(-1);
        Check(state.Snapshot().Plcs.Single(v=>v.Id==p.Id).Availability?.Status==DeviceProbeStatus.Unknown,"A backward clock change extended the network observation.");
        return Task.CompletedTask;
    }
    public static Task WindowsDriverRequiresOnlineQueueForApplicatorCycles() {
        var options=EquipmentSettingsChecks.Options(false);
        var printer=options.Markers.Single(m=>m.Id==MarkerId.Roll);
        printer.Transport="WindowsDriver";
        printer.WindowsPrinterName="Configured queue";
        var state=new RuntimeState(options);
        var target=DeviceAvailabilityWorker.Targets(options).Single(t=>t.Id==MarkerId.Roll.ToString());
        foreach(var status in new[]{DeviceProbeStatus.Unknown,DeviceProbeStatus.Unreachable,DeviceProbeStatus.ProbeError}) {
            state.Availability(target,new(status,"Очередь Windows"));
            Check(Blocked(),$"Windows queue state {status} allowed an applicator cycle.");
            state.RequirePrinter(MarkerId.Roll,standalonePrint:true);
        }
        state.Availability(target,new(DeviceProbeStatus.Reachable,"Очередь Windows"));
        state.RequirePrinter(MarkerId.Roll);
        printer.WindowsPrinterName="";
        Check(Blocked()&&Blocked(standalonePrint:true),"Windows driver accepted printing without a selected queue.");
        return Task.CompletedTask;

        bool Blocked(bool standalonePrint=false) {
            try {state.RequirePrinter(MarkerId.Roll,standalonePrint);return false;}
            catch(IOException) {return true;}
        }
    }
    public static async Task PrintingRequiresAnOpenOperatorInterface() {
        var options=EquipmentSettingsChecks.Options(false);
        var state=new RuntimeState(options,requireOperatorInterface:true);
        var marker=options.Markers.Single(m=>m.Id==MarkerId.Roll);
        var repository=new SimulationRepository();
        var transport=new CountingPrinter();
        using var printer=new PrintWorker(marker,transport,repository,state);
        await printer.StartAsync(default);
        try {
            var unit=new UnitData(UnitKind.Roll,"000001",new("040041","Test","1",new(2026,12,7)),100,0);
            await CheckDeliveryAsync("no-window",false);
            state.SetOperatorInterfaceConnected(true);
            state.SetOperatorInterfaceConnected(true);
            await CheckDeliveryAsync("two-windows",true);
            state.SetOperatorInterfaceConnected(false);
            await CheckDeliveryAsync("one-window",true);
            state.SetOperatorInterfaceConnected(false);
            await CheckDeliveryAsync("all-closed",false);
            state.SetOperatorInterfaceConnected(true);
            await CheckDeliveryAsync("reopened",true);
            Check(transport.Calls==3,"The printer received traffic without an open operator interface.");

            async Task CheckDeliveryAsync(string key,bool expected) {
                var job=await repository.GetOrCreateJobAsync(key,marker.Id,unit,default);
                try {
                    await printer.SendAsync(new(job,[1]),default).WaitAsync(TimeSpan.FromSeconds(2));
                    Check(expected,"Printing started when the operator interface was closed.");
                } catch(PrintDeliveryException ex) when(!expected&&!ex.PossiblyDelivered) {
                    Check(repository.Jobs.Single(row=>row.Id==job.Id).Stage==JobStage.Failed,"A blocked print was marked sent.");
                }
            }
        } finally {await printer.StopAsync(default);}
    }
    public static async Task IndependentBoundedPolling() {
        var options=EquipmentSettingsChecks.Options(false);options.Availability.TimeoutMs=100;var state=new RuntimeState(options);
        state.SetMarking(UnitKind.Roll,false);state.SetMarking(UnitKind.Pallet,false);
        var probe=new BlockedProbe(options.Plcs[0].Id);using var worker=new DeviceAvailabilityWorker(options,state,probe);
        var watch=Stopwatch.StartNew();await Task.WhenAll(worker.PollOnceAsync(default),worker.PollOnceAsync(default));
        Check(watch.Elapsed<TimeSpan.FromSeconds(2),"A blocked device held all other observations.");
        Check(probe.Calls.Count==8&&probe.Calls.All(p=>p.Value==1),"Concurrent polls duplicated device probes or skipped disabled marking groups.");
        Check(state.Snapshot().Markers.All(m=>m.Availability?.Status==DeviceProbeStatus.Reachable),"A blocked PLC hid printer reachability.");
        await worker.PollOnceAsync(default);
        Check(probe.Calls[options.Plcs[0].Id]==1&&probe.Calls.Where(p=>p.Key!=options.Plcs[0].Id).All(p=>p.Value==2),"A hung native operation spawned another probe.");
        Check(state.Snapshot().Plcs.All(p=>!p.CanCommand)&&!state.MarkingEnabled(UnitKind.Roll),"Diagnostic polling enabled production.");
        probe.Gate.SetResult(new(DeviceProbeStatus.Reachable,"ICMP"));
        options.Simulation=true;int count=probe.Calls.Values.Sum();await worker.PollOnceAsync(default);Check(count==probe.Calls.Values.Sum(),"Simulation probed physical endpoints.");
        var before=probe.Calls.ToDictionary();
        options.Simulation=false;options.Availability.Enabled=false;await worker.PollOnceAsync(default);
        foreach(var target in DeviceAvailabilityWorker.Targets(options)) {
            int expected=before[target.Id]+(target.Kind==NetworkDeviceKind.Printer?1:0);
            Check(probe.Calls[target.Id]==expected,"Disabling diagnostic probes must leave only printer readiness polling.");
        }
    }
    public static async Task TcpFallbackIsReadOnly() {
        var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();
        try {
            int port=((IPEndPoint)listener.LocalEndpoint).Port;int calls=0;
            var probe=new NetworkDeviceAvailabilityProbe((host,timeout,ct)=>{calls++;return Task.FromResult(new DeviceProbeResult(DeviceProbeStatus.Unreachable,"ICMP"));});
            using var deadline=new CancellationTokenSource(3000);var accept=listener.AcceptTcpClientAsync(deadline.Token);
            var result=await probe.CheckAsync(new(NetworkDeviceKind.Printer,"test","127.0.0.1",port,"IcmpThenTcp"),750,deadline.Token);
            using var peer=await accept;byte[] one=new byte[1];int bytes=await peer.GetStream().ReadAsync(one,deadline.Token);
            Check(result.Status==DeviceProbeStatus.Reachable&&result.Method=="TCP"&&calls==1&&bytes==0,"Fallback sent application/print bytes or did not recover blocked ICMP.");
            var pingOnly=new NetworkDeviceAvailabilityProbe((host,timeout,ct)=>Task.FromResult(new DeviceProbeResult(DeviceProbeStatus.Reachable,"ICMP",1)));
            var ping=await pingOnly.CheckAsync(new(NetworkDeviceKind.Plc,"test","127.0.0.1",port,"IcmpThenTcp"),750,deadline.Token);
            Check(ping.Status==DeviceProbeStatus.Reachable&&ping.Method=="ICMP"&&!listener.Pending(),"Successful ICMP opened an unnecessary S7 socket.");
            using var stopped=new CancellationTokenSource();stopped.Cancel();bool cancelled=false;
            try{await probe.CheckAsync(new(NetworkDeviceKind.Plc,"test","127.0.0.1",port,"Tcp"),750,stopped.Token);}catch(OperationCanceledException){cancelled=true;}
            Check(cancelled,"Shutdown cancellation became a network error.");
        } finally {listener.Stop();}
    }
    private sealed class Clock:TimeProvider {
        public long Ticks;public DateTimeOffset Utc=DateTimeOffset.UnixEpoch;
        public override long TimestampFrequency=>TimeSpan.TicksPerSecond;
        public override long GetTimestamp()=>Ticks;public override DateTimeOffset GetUtcNow()=>Utc;
    }
    private sealed class BlockedProbe(string blocked):IDeviceAvailabilityProbe {
        public ConcurrentDictionary<string,int> Calls=[];
        public TaskCompletionSource<DeviceProbeResult> Gate=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<DeviceProbeResult> CheckAsync(DeviceProbeTarget t,int timeout,CancellationToken ct) {
            Calls.AddOrUpdate(t.Id,1,(_,n)=>n+1);return t.Id==blocked?Gate.Task:Task.FromResult(new DeviceProbeResult(DeviceProbeStatus.Reachable,"ICMP",1));
        }
    }
}
