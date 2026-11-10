using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using PackLabelling.Contracts;
using PackLabelling.Core;

namespace PackLabelling.Infrastructure;

public sealed class NetworkDeviceAvailabilityProbe : IDeviceAvailabilityProbe {
    private readonly Func<string,int,CancellationToken,Task<DeviceProbeResult>> _icmp;
    public NetworkDeviceAvailabilityProbe():this(IcmpAsync){}
    public NetworkDeviceAvailabilityProbe(Func<string,int,CancellationToken,Task<DeviceProbeResult>> icmp){_icmp=icmp;}
    public async Task<DeviceProbeResult> CheckAsync(DeviceProbeTarget target,int timeoutMs,CancellationToken ct) {
        ct.ThrowIfCancellationRequested();
        if(target.Queue is not null)return await Task.Run(()=>WindowsQueueAvailability.Read(target.Queue),CancellationToken.None);
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);deadline.CancelAfter(timeoutMs);
        var watch=Stopwatch.StartNew();DeviceProbeResult? ping=null;
        try {
            if(target.Mode!="Tcp") {
                int budget=target.Mode=="IcmpThenTcp"?Math.Max(1,timeoutMs/2):timeoutMs;
                ping=await _icmp(target.Host,budget,deadline.Token).WaitAsync(TimeSpan.FromMilliseconds(budget),deadline.Token);
                if(ping.Status==DeviceProbeStatus.Reachable||target.Mode=="Icmp")return ping;
            }
            // Connection only. No S7 session, FTP login, print data or application bytes.
            using var tcp=new TcpClient();await tcp.ConnectAsync(target.Host,target.Port,deadline.Token);
            return new(DeviceProbeStatus.Reachable,"TCP",watch.ElapsedMilliseconds);
        } catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
          catch(Exception ex) when(ex is SocketException or OperationCanceledException or TimeoutException or PingException) {
            // A timeout of ICMP still allows TCP within the overall deadline.
            if(ping is null&&target.Mode=="IcmpThenTcp"&&watch.ElapsedMilliseconds<timeoutMs) {
                try {
                    using var tcp=new TcpClient();await tcp.ConnectAsync(target.Host,target.Port,deadline.Token);
                    return new(DeviceProbeStatus.Reachable,"TCP",watch.ElapsedMilliseconds);
                } catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
                  catch(Exception fallback) when(fallback is SocketException or OperationCanceledException) {
                    return new(DeviceProbeStatus.Unreachable,"ICMP + TCP",Error:"Устройство не ответило на ICMP и TCP: "+fallback.Message);
                }
            }
            return new(DeviceProbeStatus.Unreachable,target.Mode=="Icmp"?"ICMP":target.Mode=="Tcp"?"TCP":"ICMP + TCP",Error:ex is OperationCanceledException or TimeoutException?"Нет ответа за отведённое время.":ex.Message);
        }
    }
    private static async Task<DeviceProbeResult> IcmpAsync(string host,int timeoutMs,CancellationToken ct) {
        try {
            using var ping=new Ping();var reply=await ping.SendPingAsync(host,TimeSpan.FromMilliseconds(timeoutMs),new byte[16],new PingOptions(64,false),ct);
            return reply.Status==IPStatus.Success?new(DeviceProbeStatus.Reachable,"ICMP",reply.RoundtripTime):new(DeviceProbeStatus.Unreachable,"ICMP",Error:reply.Status.ToString());
        } catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
          catch(Exception ex) when(ex is PingException or PlatformNotSupportedException or System.Security.SecurityException) {
            return new(DeviceProbeStatus.ProbeError,"ICMP",Error:ex.Message);
        }
    }
}
