using PackLabelling.Contracts;
using PackLabelling.Core;
using PackLabelling.Infrastructure;

internal static class ApplicationRecoveryChecks {
    private static void Check(bool ok,string message){if(!ok)throw new Exception(message);}
    private static async Task RequireRecovery(Task attempt) {
        try {await attempt.WaitAsync(TimeSpan.FromSeconds(6));}
        catch(ApplicationRecoveryRequiredException){return;}
        throw new Exception("Expected an operator decision.");
    }
    private static async Task<Task> Retry(Fixture f,MarkerId marker) {
        var pending=(await f.Repository.ReadRollRecoveriesAsync(default)).Single();
        Check(pending.Marker==marker,"Recovery addressed the wrong applicator.");
        Check(f.Markers[marker].TryQueue(MarkerAction.RetryApplication,"operator-repeat",null,out var done,failedJob:pending.JobId),"Operator retry was not queued.");
        return done;
    }
    public static async Task TwoAttempts() {
        foreach(int failures in new[]{1,2}) {
            await using var f=new Fixture(recoveries:true);
            f.Plcs[MarkerId.Roll].ApplyFailures=failures;await f.Start();
            var unit=f.Roll with{LabelFields=System.Collections.Immutable.ImmutableSortedDictionary.Create<string,string>().Add("УникКод","UNCHANGED-QR000000000000000")};
            Check(f.Markers[MarkerId.Roll].TryQueue(MarkerAction.PrintAndApply,"retry-apply",unit,out var done),"Queue rejected.");
            await RequireRecovery(done);
            Check(f.Printers[MarkerId.Roll].Calls==1&&f.Plcs[MarkerId.Roll].Applications==1,"The failed cycle reprinted without a decision.");
            Check((await f.Repository.ReadHistoryAsync(default)).Length==0,"An unconfirmed label appeared in production.");
            var retry=await Retry(f,MarkerId.Roll);
            if(failures==1)await retry.WaitAsync(TimeSpan.FromSeconds(6));else await RequireRecovery(retry);
            Check(f.Plcs[MarkerId.Roll].Applications==2&&f.Printers[MarkerId.Roll].Calls==2,"Wrong application/print attempt count.");
            Check(f.Repository.Jobs.All(j=>j.Unit.LabelFields!["УникКод"]=="UNCHANGED-QR000000000000000"),"Retry changed the code.");
            var pending=await f.Repository.ReadRollRecoveriesAsync(default);
            Check(failures==1?pending.Length==0:pending.Length==1&&pending[0].Attempts==2,"Wrong recovery prompt state.");
            var history=await f.Repository.ReadHistoryAsync(default);
            Check(failures==1?history is [{Stage:JobStage.Applied}]:history.Length==0,"Production did not reflect the confirmed result of the retry.");
        }
    }
    public static async Task ApplyDelivery() {
        foreach(bool commitSent in new[]{false,true}) {
            await using var f=new Fixture(includeLines:true,recoveries:true);
            var line=f.LinePlcs[UnitKind.Roll];
            var plc=f.Plcs[MarkerId.Roll];
            line.ApplyRequest=true;
            plc.FailBeforeApplyCommit=!commitSent;
            plc.LoseApplyAcknowledgement=commitSent;
            await f.Start();
            f.State.SetMarking(UnitKind.Pallet,false);
            f.State.SetDatabase(true);
            f.State.SetRunning(true);
            var expected=commitSent?JobStage.Uncertain:JobStage.Failed;
            using var timeout=new CancellationTokenSource(6000);
            while(f.Repository.Jobs.SingleOrDefault()?.Stage!=expected||f.State.LineBusy(UnitKind.Roll))
                await Task.Delay(20,timeout.Token);
            var recoveries=await f.Repository.ReadRollRecoveriesAsync(default);
            var lineOptions=f.Settings.Plcs.Single(p=>p.Role==PlcRole.RollLine);
            var request=await f.Repository.AcceptRequestAsync($"{lineOptions.Id}/{lineOptions.SequenceEpoch}/1",default);
            Check(plc.Applications==(commitSent?1:0)&&line.Completions==0,"A failed write confirmed or repeated the application.");
            Check(recoveries.Length==(commitSent?1:0),"The operator was asked about an unsent application, or a lost response went unnoticed.");
            Check(request.Stage==(commitSent?RequestStage.Uncertain:RequestStage.Faulted),"The line did not retain the correct result.");
            Check(line.Rejections==(commitSent?0:1),"The line received the wrong failure response.");
            if(commitSent) {
                while(f.State.Frame(MarkerId.Roll.ToString()) is null)
                    await Task.Delay(20,timeout.Token);
                var commands=new OperatorCommands(f.State,f.Repository,f.Markers.Values,options:f.Settings,rollRecovery:f.Repository);
                var reset=await commands.ExecuteAsync(new(Guid.NewGuid(),CommandKind.Reset,MarkerId.Roll),timeout.Token);
                Check(reset.Accepted,"Applicator reset failed: "+reset.Message);
                var pending=(await f.Repository.ReadRollRecoveriesAsync(default)).Single();
                Check(pending.JobId==recoveries[0].JobId&&f.State.RollResume is null,"Reset replaced a job that still needed confirmation.");
            }
        }
    }
    public static async Task PalletSides() {
        foreach(var id in new[]{MarkerId.PalletSide1,MarkerId.PalletSide2}) {
            await using var f=new Fixture(recoveries:true);f.Plcs[id].ApplyFailures=1;await f.Start();
            Check(f.Markers[id].TryQueue(MarkerAction.PrintAndApply,"pallet-attempt",f.Pallet,out var done),"Queue rejected.");
            await RequireRecovery(done);
            await (await Retry(f,id)).WaitAsync(TimeSpan.FromSeconds(6));
            Check(f.Plcs[id].Applications==2&&f.Plcs.Where(p=>p.Key!=id).All(p=>p.Value.Applications==0),"A pallet retry moved another applicator.");
        }
    }
    public static async Task RetryPreparationFailures() {
        foreach(string failure in new[]{"permit","confirmation","transport"}) {
            Action beforeRetry=()=>{};
            await using var f=new Fixture(_=>new RetryRenderer(()=>beforeRetry()),recoveries:true);
            var plc=f.Plcs[MarkerId.Roll];
            var printer=f.Printers[MarkerId.Roll];
            plc.ApplyFailures=1;
            f.Settings.PrepareAckTimeoutMs=1000;
            f.Settings.PrintedTimeoutMs=1000;
            beforeRetry=()=>{
                if(failure=="permit")plc.IssuePrintPermit=false;
                if(failure=="confirmation")plc.ConfirmPrint=false;
                if(failure=="transport")printer.Fail=true;
            };
            await f.Start();
            Check(f.Markers[MarkerId.Roll].TryQueue(MarkerAction.PrintAndApply,"retry-"+failure,f.Roll,out var done),"Queue rejected.");
            await RequireRecovery(done);
            var retry=await Retry(f,MarkerId.Roll);
            bool failed=false;
            try {await retry.WaitAsync(TimeSpan.FromSeconds(6));}
            catch(Exception ex) when(ex is TimeoutException or IOException) {failed=true;}
            Check(failed,"Retry preparation failure was accepted: "+failure);
            Check(plc.Applications==1,"An unconfirmed retry moved the applicator: "+failure);
            Check(printer.Calls==(failure=="permit"?1:2),"Retry printed without permission or repeated an uncertain delivery: "+failure);
            Check(f.Repository.Jobs.Length==2&&f.Repository.Jobs.All(j=>j.Stage==JobStage.Uncertain),"Failed retry lost its durable audit: "+failure);
            var pending=await f.Repository.ReadRollRecoveriesAsync(default);
            Check(pending.Length==1&&pending[0].Attempts==2,"Failed retry did not require operator recovery: "+failure);
        }
    }
    private sealed class RetryRenderer(Action beforeRetry):IPrintRenderer {
        private int _calls;
        public Task<byte[]> RenderAsync(PrintJob job,CancellationToken ct) {
            if(++_calls==2)beforeRetry();
            return new SimulationRenderer().RenderAsync(job,ct);
        }
    }
}
