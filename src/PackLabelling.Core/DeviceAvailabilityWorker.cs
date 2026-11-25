using Microsoft.Extensions.Hosting;
using System.Collections.Concurrent;
using System.Diagnostics;
using PackLabelling.Contracts;

namespace PackLabelling.Core;

public sealed class DeviceAvailabilityOptions {
    public bool Enabled {get;set;}=true;
    public int PollIntervalMs {get;set;}=2000;
    public int TimeoutMs {get;set;}=750;
    public int ExpiryMs {get;set;}=10000;
    public string ProbeMode {get;set;}="IcmpThenTcp";
    public void Validate() {
        if(PollIntervalMs is <500 or >60000||TimeoutMs is <100 or >10000||ExpiryMs<PollIntervalMs+2*TimeoutMs||ExpiryMs>300000||ProbeMode is not ("Icmp" or "Tcp" or "IcmpThenTcp"))
            throw new ArgumentException("Некорректные параметры опроса устройств: интервал 500..60000 мс, таймаут 100..10000 мс, срок актуальности не меньше интервала плюс два таймаута.");
    }
    public static void ValidateOverride(string mode) {
        if(mode is not ("Default" or "Icmp" or "Tcp" or "IcmpThenTcp"))throw new ArgumentException("Выберите Default, Icmp, Tcp или IcmpThenTcp для проверки доступности.");
    }
}
public sealed record DeviceProbeTarget(NetworkDeviceKind Kind,string Id,string Host,int Port,string Mode,string? Queue=null) {
    public string Endpoint=>Queue??(Host.Length==0?"":Host+":"+Port);
    public bool Configured=>Queue is not null?!string.IsNullOrWhiteSpace(Queue):!string.IsNullOrWhiteSpace(Host)&&Port is >0 and <=65535;
}
public sealed record DeviceProbeResult(DeviceProbeStatus Status,string Method,long? RoundTripMs=null,string? Error=null);
public interface IDeviceAvailabilityProbe {Task<DeviceProbeResult> CheckAsync(DeviceProbeTarget target,int timeoutMs,CancellationToken ct);}

// Printer reachability is checked by the PC before starting a job.
public sealed class DeviceAvailabilityWorker(EquipmentOptions options,RuntimeState state,IDeviceAvailabilityProbe probe):BackgroundService {
    private readonly ConcurrentDictionary<string,Task<DeviceProbeResult>> _pending=[];
    private readonly SemaphoreSlim _pollGate=new(1,1);
    private readonly DeviceProbeTarget[] _targets=Targets(options);
    public static DeviceProbeTarget[] Targets(EquipmentOptions options) {
        string Mode(string value)=>value=="Default"?options.Availability.ProbeMode:value;
        var targets=new List<DeviceProbeTarget>();
        foreach(var p in options.Plcs) {
            bool valid=Uri.TryCreate(p.EndpointUrl,UriKind.Absolute,out var uri)&&uri.Scheme=="s7";
            targets.Add(new(NetworkDeviceKind.Plc,p.Id,valid?uri!.Host.Trim('[',']'):"",valid?uri!.Port:0,Mode(p.AvailabilityMode)));
        }
        foreach(var p in options.Markers) {
            bool queue=p.Transport=="WindowsDriver";
            targets.Add(new(NetworkDeviceKind.Printer,p.Id.ToString(),queue?"":p.Host,p.Port,Mode(p.AvailabilityMode),queue?p.WindowsPrinterName:null));
        }
        return targets.ToArray();
    }
    public async Task PollOnceAsync(CancellationToken ct) {
        if(options.Simulation)return;
        if(!await _pollGate.WaitAsync(0,ct))return;
        try {await Task.WhenAll(_targets.Where(t=>options.Availability.Enabled||t.Kind==NetworkDeviceKind.Printer).Select(t=>PollAsync(t,ct)));}
        finally {_pollGate.Release();}
    }
    private async Task PollAsync(DeviceProbeTarget target,CancellationToken ct) {
        string key=target.Kind+"/"+target.Id;
        if(!target.Configured){state.Availability(target,new(DeviceProbeStatus.NotConfigured,"—",Error:"Укажите адрес устройства или очередь Windows."));return;}
        if(_pending.TryGetValue(key,out var pending)&&!pending.IsCompleted) {
            state.Availability(target,new(DeviceProbeStatus.ProbeError,"Проверка",Error:"Предыдущая проверка ещё не завершена."));return;
        }
        try {
            var task=probe.CheckAsync(target,options.Availability.TimeoutMs,ct);_pending[key]=task;
            // The extra 250 ms lets a transport return its own classified timeout first.
            var result=await task.WaitAsync(TimeSpan.FromMilliseconds(options.Availability.TimeoutMs+250),ct);
            state.Availability(target,result);
        } catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
          catch(Exception ex) {
            if(_pending.TryGetValue(key,out var task))_ = task.ContinueWith(t=>{_=t.Exception;},CancellationToken.None,TaskContinuationOptions.OnlyOnFaulted|TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
            state.Availability(target,new(DeviceProbeStatus.ProbeError,"Проверка",Error:ex is TimeoutException?"Проверка устройства не завершилась вовремя.":ex.Message));
        }
    }
    protected override async Task ExecuteAsync(CancellationToken stoppingToken) {
        if(options.Simulation||(!options.Availability.Enabled&&!_targets.Any(t=>t.Kind==NetworkDeviceKind.Printer)))return;
        try {while(!stoppingToken.IsCancellationRequested){var started=Stopwatch.GetTimestamp();await PollOnceAsync(stoppingToken);
            var pause=TimeSpan.FromMilliseconds(options.Availability.PollIntervalMs)-Stopwatch.GetElapsedTime(started);
            if(pause>TimeSpan.Zero)await Task.Delay(pause,stoppingToken);}}
        catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested){}
    }
}
