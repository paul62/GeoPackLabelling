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
            using var timeout=new CancellationTokenSource(6000);
            while(f.Repository.Jobs.SingleOrDefault()?.Stage!=JobStage.Uncertain||f.State.LineBusy(UnitKind.Roll))
                await Task.Delay(20,timeout.Token);
            var recoveries=await f.Repository.ReadRollRecoveriesAsync(default);
            var lineOptions=f.Settings.Plcs.Single(p=>p.Role==PlcRole.RollLine);
            var request=await f.Repository.AcceptRequestAsync($"{lineOptions.Id}/{lineOptions.SequenceEpoch}/1",default);
            Check(plc.Applications==(commitSent?1:0)&&line.Completions==0,"A failed write confirmed or repeated the application.");
            Check(recoveries.Length==1,"The printed label was lost when the apply command failed.");
            Check(request.Stage==RequestStage.Uncertain,"The line did not retain the operator decision.");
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
    private static async Task WaitFor(Func<bool> ready) {
        using var timeout=new CancellationTokenSource(6000);
        while(!ready())await Task.Delay(20,timeout.Token);
    }

    public static async Task ManualAfterUnconfirmedPrint() {
        await using var f=new Fixture(includeLines:true,recoveries:true);
        var line=f.LinePlcs[UnitKind.Roll];
        var app=f.Plcs[MarkerId.Roll];
        f.Settings.ApplyTimeoutMs=1500;
        app.ConfirmPrint=false;
        line.ApplyRequest=true;
        await f.Start();f.State.SetDatabase(true);f.State.SetMarking(UnitKind.Pallet,false);f.State.SetRunning(true);
        await WaitFor(()=>f.State.Snapshot().RollRecoveries?.Length==1&&!f.State.LineBusy(UnitKind.Roll));
        var pending=f.State.Snapshot().RollRecoveries!.Single();
        Check(line.Completions==0&&app.Applications==0&&f.Printers[MarkerId.Roll].Calls==1,
            "An unconfirmed print was treated as applied or printed again.");
        app.ClearLabel();
        await WaitFor(()=>f.State.Frame(MarkerId.Roll.ToString())?.Cycle==ApplicatorStep.Idle);
        var commands=new OperatorCommands(f.State,f.Repository,f.Markers.Values,options:f.Settings,rollRecovery:f.Repository);
        var confirmed=await commands.ExecuteAsync(new(Guid.NewGuid(),CommandKind.ConfirmManualRollApplied,JobId:pending.JobId),default);
        Check(confirmed.Accepted,confirmed.Message);
        await WaitFor(()=>line.Completions==1);
        Check(f.Repository.Jobs.Single().Stage==JobStage.Applied&&app.Applications==0&&f.Printers[MarkerId.Roll].Calls==1,
            "Manual application did not finish the original request without a reprint.");
    }

    public static async Task RetryBeforeApplyRequest() {
        await using var f=new Fixture(includeLines:true,recoveries:true);
        var line=f.LinePlcs[UnitKind.Roll];
        var app=f.Plcs[MarkerId.Roll];
        await f.Start();f.State.SetDatabase(true);f.State.SetMarking(UnitKind.Pallet,false);f.State.SetRunning(true);
        await WaitFor(()=>line.Preparations==1);
        app.ClearLabel();
        await WaitFor(()=>f.State.Snapshot().RollRecoveries?.Length==1&&!f.State.LineBusy(UnitKind.Roll));
        var pending=f.State.Snapshot().RollRecoveries!.Single();
        Check(line.Request&&!line.ApplyRequest&&app.Applications==0&&f.Printers[MarkerId.Roll].Calls==1,
            "Losing the prepared label abandoned the preparation request or retried automatically.");
        var commands=new OperatorCommands(f.State,f.Repository,f.Markers.Values,options:f.Settings,rollRecovery:f.Repository);
        var retry=await commands.ExecuteAsync(new(Guid.NewGuid(),CommandKind.RetryApplication,JobId:pending.JobId),default);
        Check(retry.Accepted,retry.Message);
        await WaitFor(()=>line.Preparations==2);
        Check(app.Applications==0&&f.Printers[MarkerId.Roll].Calls==2,"A retry skipped the line apply request.");
        line.ApplyRequest=true;
        await WaitFor(()=>line.Completions==1);
        Check(app.Applications==1&&f.Repository.Jobs.Count(job=>job.Stage==JobStage.Applied)==1,
            "Retry did not complete the original request.");
    }

    public static async Task RetryHeldWinderRequest() {
        foreach(bool rollChanges in new[]{false,true}) {
            var source=new FixedPrintSource();
            var artifacts=new MemoryPrintArtifactStore();
            await using var f=new Fixture(state=>new ArchivedPrintRenderer(source,artifacts,state),includeLines:true,recoveries:true);
            var app=f.Plcs[MarkerId.Roll];
            var line=f.LinePlcs[UnitKind.Roll];
            var lineOptions=f.Settings.Plcs.Single(p=>p.Role==PlcRole.RollLine);
            line.ContractVersion=6;
            line.HoldLineRequests=true;
            line.WinderSession=100;
            line.WinderOffer=1;
            line.Request=false;
            line.OfferedSequence=line.ApplySequence=0;
            f.Settings.PrepareAckTimeoutMs=2500;
            app.ApplyFailures=1;
            await f.Start();f.State.SetDatabase(true);f.State.SetMarking(UnitKind.Pallet,false);f.State.SetRunning(true);
            const string qr="UNCHANGED-QR000000000000000";
            var unit=f.Roll with{LabelFields=System.Collections.Immutable.ImmutableSortedDictionary.Create<string,string>().Add("УникКод",qr)};
            Check(f.Markers[MarkerId.Roll].TryQueue(MarkerAction.PrintAndApply,"manual/failed-roll",unit,out var first),"Initial job was not queued.");
            await RequireRecovery(first);
            var pending=(await f.Repository.ReadRollRecoveriesAsync(default)).Single();
            line.Request=line.ApplyRequest=line.WinderOfferActive=true;
            await WaitFor(()=>f.State.Frame(lineOptions.Id) is {Request:true,ApplyRequest:true,RequestSequence:>0});
            uint oldSequence=line.OfferedSequence;
            string oldKey=PlcAreas.RequestKey(lineOptions,f.State.Frame(lineOptions.Id)!,oldSequence);
            if(rollChanges)line.OnWinderReoffer=()=>line.UnitNumber++;
            var commands=new OperatorCommands(f.State,f.Repository,f.Markers.Values,options:f.Settings,rollRecovery:f.Repository);
            var reply=await commands.ExecuteAsync(new(Guid.NewGuid(),CommandKind.RetryApplication,JobId:pending.JobId),default);
            Check(reply.Accepted,reply.Message);
            await WaitFor(()=>line.WinderOffer==2&&!f.State.Snapshot().Markers.Single(m=>m.Id==MarkerId.Roll).Busy);
            if(rollChanges) {
                Check(f.Printers[MarkerId.Roll].Calls==1&&app.Applications==1&&line.Completions==0,
                    "The saved label was printed or applied for a different roll.");
                Check((await f.Repository.ReadRollRecoveriesAsync(default)).Single().JobId==pending.JobId,
                    "The original recovery was lost when the roll changed.");
                continue;
            }
            await WaitFor(()=>line.Completions==1);
            uint sequence=line.OfferedSequence;
            var retry=f.Repository.Jobs.Single(j=>j.ApplicationAttempt==2);
            string key=PlcAreas.RequestKey(lineOptions,f.State.Frame(lineOptions.Id)!,sequence);
            Check(sequence!=0&&sequence!=oldSequence&&line.ApplySequence==sequence&&line.Request&&line.ApplyRequest,
                "The retry did not get a fresh request while both signals stayed active.");
            Check(retry.Stage==JobStage.Applied&&retry.Unit.Number==unit.Number&&retry.Unit.LabelFields!["УникКод"]==qr&&
                retry.Unit.LabelFields[ManualArticles.LineRequestKey]==key&&retry.RetryRoot==pending.JobId,
                "The retry lost its original roll, QR or link to the new request.");
            Check((await f.Repository.ReadRequestAsync(key,default))?.Stage==RequestStage.Completed&&
                (await f.Repository.ReadRequestAsync(oldKey,default))?.Stage!=RequestStage.Completed,
                "The line completion was not bound to the new request.");
            var original=await artifacts.ReadArtifactAsync(pending.JobId,default);
            var reprint=await artifacts.ReadArtifactAsync(retry.Id,default);
            Check(source.Calls==1&&original is not null&&reprint is not null&&original.Prn.SequenceEqual(reprint.Prn),
                "The retry rendered a new label instead of printing the archived bytes.");
            Check(f.Printers[MarkerId.Roll].Calls==2&&app.Applications==2,"The retry printed or applied more than once.");
        }
    }

    private sealed class FixedPrintSource : IPreparedPrintRenderer {
        public int Calls {get;private set;}
        public Task<byte[]> RenderAsync(PrintJob job,CancellationToken ct)=>throw new InvalidOperationException();
        public Task<PreparedPrint> PrepareAsync(PrintJob job,CancellationToken ct) {
            Calls++;
            return Task.FromResult(new PreparedPrint([1,2,3]));
        }
    }

    public static async Task StandalonePrintDoesNotPrompt() {
        await using var f=new Fixture(recoveries:true);
        f.Printers[MarkerId.Roll].Fail=true;
        await f.Start();
        try {await f.Markers[MarkerId.Roll].PrintWithoutApplicatorAsync("manual/print-only",f.Roll,default);}
        catch(PrintDeliveryException) { }
        await f.Repository.RecoverAsync(default);
        Check(f.Printers[MarkerId.Roll].Calls==1&&(await f.Repository.ReadRollRecoveriesAsync(default)).Length==0,
            "Standalone printing created an application recovery.");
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
