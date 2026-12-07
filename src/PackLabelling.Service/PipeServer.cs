using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Extensions.Hosting;
using PackLabelling.Contracts;
using PackLabelling.Core;
using PackLabelling.Infrastructure;

namespace PackLabelling.Service;

public sealed class PipeServer(EquipmentOptions options,OperatorCommands commands,RuntimeState state) : BackgroundService {
    public event Action? ShutdownRequested;
    private readonly SemaphoreSlim _slots=new(4,4);
    private readonly List<Task> _clients=[];
    protected override async Task ExecuteAsync(CancellationToken ct) {
        try {
            while(!ct.IsCancellationRequested) {
                await _slots.WaitAsync(ct);
                NamedPipeServerStream? pipe=null;
                try {
                    pipe=CreatePipe();
                    await pipe.WaitForConnectionAsync(ct);
                } catch {if(pipe is not null)await pipe.DisposeAsync();_slots.Release();throw;}
                _clients.RemoveAll(t=>t.IsCompleted);
                _clients.Add(ClientAsync(pipe,ct));
            }
        } catch(OperationCanceledException) when(ct.IsCancellationRequested){ }
        finally {await Task.WhenAll(_clients);}
    }
    private NamedPipeServerStream CreatePipe() {
        var security=new PipeSecurity();
        security.SetAccessRuleProtection(true,false);
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid,null),PipeAccessRights.FullControl,AccessControlType.Deny));
        foreach(var sid in new[]{new SecurityIdentifier(WellKnownSidType.LocalSystemSid,null),new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid,null),WindowsIdentity.GetCurrent().User!})
            security.AddAccessRule(new PipeAccessRule(sid,PipeAccessRights.FullControl,AccessControlType.Allow));
        IdentityReference operators=string.IsNullOrWhiteSpace(options.OperatorGroup)
            ?new SecurityIdentifier(WellKnownSidType.InteractiveSid,null):new NTAccount(options.OperatorGroup);
        security.AddAccessRule(new PipeAccessRule(operators,PipeAccessRights.ReadWrite,AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(options.PipeName,PipeDirection.InOut,4,PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous,4096,4096,security);
    }
    private async Task ClientAsync(NamedPipeServerStream pipe,CancellationToken host) {
        await using var owned=pipe;
        try {
            while(!host.IsCancellationRequested) {
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(host);
                timeout.CancelAfter(20000);
                var request=await PipeWire.ReadAsync<UiRequest>(pipe,timeout.Token);
                bool requiresAdmin=ApplicationConfigurationPolicy.RequiresAdministrator(request.Kind);
                bool administrator=false;
                if(requiresAdmin)try {
                    pipe.RunAsClient(()=>{using var identity=WindowsIdentity.GetCurrent(true);administrator=identity is not null&&new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);});
                } catch(UnauthorizedAccessException) { }
                UiReply reply;
                if(requiresAdmin&&!administrator)
                    reply=new(request.Id,false,"Эта операция доступна только администратору компьютера.",state.Snapshot());
                else if(request.Kind==CommandKind.CheckDatabaseConnections) {
                    var checks=await SqlConnectionDiagnostics.CheckConnectionsAsync(
                        ()=>options.LocalSqlConnectionString,()=>options.ConnectionString,timeout.Token);
                    reply=new(request.Id,true,"",state.Snapshot(),DatabaseConnections:checks);
                } else reply=await commands.ExecuteAsync(request,timeout.Token);
                await PipeWire.WriteAsync(pipe,reply,timeout.Token);
                if(reply.Accepted&&request.Kind is CommandKind.StopForSettings or CommandKind.RestartEquipmentService){ShutdownRequested?.Invoke();return;}
            }
        } catch(Exception ex) when(ex is IOException or OperationCanceledException or System.Text.Json.JsonException or InvalidDataException){ }
        catch(Exception ex){state.Log("Интерфейс",ex.Message,"Ошибка");}
        finally{_slots.Release();}
    }
}
