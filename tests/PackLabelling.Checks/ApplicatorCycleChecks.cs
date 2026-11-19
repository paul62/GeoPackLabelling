using PackLabelling.Contracts;
using PackLabelling.Core;

internal static class ApplicatorCycleChecks {
    private static readonly ApplicatorInputs Home=new();
    private static void Check(bool value,string message){if(!value)throw new Exception(message);}
    private static async Task Eventually(Func<bool> condition,int ms=4000){using var timeout=new CancellationTokenSource(ms);while(!condition())await Task.Delay(20,timeout.Token);}
    private static ApplicatorCycle Printing(){var c=new ApplicatorCycle(new());c.Scan(Home,0,new(PlcCommandCode.AnnouncePrint,42));c.Scan(Home,100);return c;}
    private static ApplicatorCycle Prepared(){var c=Printing();c.Scan(Home with{Label=true,PrintFinished=true},20);return c;}
    private static ApplicatorCycle Forward(){var c=Prepared();c.Scan(Home with{Label=true},0,new(PlcCommandCode.Apply,42));return c;}
    private static ApplicatorCycle Returning(){var c=Forward();c.Scan(new(false,true,true),20);return c;}
    public static Task Nominal() {
        var lead=new ApplicatorCycle(new());lead.Scan(Home,0,new(PlcCommandCode.AnnouncePrint,42));
        Check(lead.Blow&&lead.PrintPermitSequence==0&&lead.Step==ApplicatorStep.AirAssist,"Printing was permitted before the air-assist lead time.");
        lead.Scan(Home,99);Check(lead.PrintPermitSequence==0,"Air-assist lead time was shortened.");
        var c=Printing();Check(c.Blow&&!c.Vacuum&&!c.ForwardValve&&c.PrintPermitSequence==42,"Air assist was not established before printing.");
        c.Scan(Home with{Label=true},20);Check(c.Step==ApplicatorStep.Printing&&c.PrintedSequence==0,"Label sensor alone was treated as EndOfPrint.");
        c.Scan(Home with{Label=true,PrintFinished=true},20);
        Check(c.Step==ApplicatorStep.AwaitingApply&&c.Vacuum&&!c.Blow&&c.PrintedSequence==42,"Print completion did not switch air assist to vacuum.");
        c.Scan(Home with{Label=true},1000);Check(!c.ForwardValve&&!c.SuccessPulse,"Preparation moved the applicator without an apply request.");
        c.Scan(Home with{Label=true},0,new(PlcCommandCode.Apply,41));Check(!c.ForwardValve,"Stale job moved the applicator.");
        c.Scan(Home with{Label=true},0,new(PlcCommandCode.Apply,42));Check(c.ForwardValve&&c.Vacuum,"Apply did not move forward with vacuum.");
        c.Scan(new(false,true,true),100);Check(!c.ForwardValve&&c.BackValve(new(false))&&!c.Vacuum,"Contact did not reverse motion and release vacuum.");
        c.Scan(Home,100);Check(c.BackValve(Home)&&c.AppliedSequence==0&&!c.SuccessPulse,"Home stopped upward holding or confirmed application too early.");
        c.Scan(Home,200);Check(c.AppliedSequence==42&&c.SuccessPulse&&c.Step==ApplicatorStep.Idle,"Home and label removal did not confirm success.");
        c.Scan(Home,10,new(PlcCommandCode.Apply,42));Check(!c.SuccessPulse&&!c.ForwardValve&&c.BackValve(Home),"Duplicate command interrupted holding at home.");
        return Task.CompletedTask;
    }
    public static Task Alarms() {
        var cases=new (ApplicatorFault,Func<ApplicatorCycle>)[] {
            (ApplicatorFault.LabelBeforePrint,()=>{var c=new ApplicatorCycle(new());c.Scan(Home with{Label=true},0,new(PlcCommandCode.AnnouncePrint,1));return c;}),
            (ApplicatorFault.PadBeforePrint,()=>{var c=new ApplicatorCycle(new());c.Scan(Home with{PadContact=true},0,new(PlcCommandCode.AnnouncePrint,1));return c;}),
            (ApplicatorFault.NotHome,()=>{var c=new ApplicatorCycle(new());c.Scan(Home with{Home=false},0,new(PlcCommandCode.AnnouncePrint,1));return c;}),
            (ApplicatorFault.PrintFinishedStuck,()=>{var c=new ApplicatorCycle(new());c.Scan(Home with{PrintFinished=true},0,new(PlcCommandCode.AnnouncePrint,1));return c;}),
            (ApplicatorFault.PrintTimeout,()=>{var c=Printing();c.Scan(Home,15000);return c;}),
            (ApplicatorFault.NoLabelAfterPrint,()=>{var c=Printing();c.Scan(Home with{PrintFinished=true},20);c.Scan(Home,1000);return c;}),
            (ApplicatorFault.LabelLost,()=>{var c=Prepared();c.Scan(Home,20);return c;}),
            (ApplicatorFault.LowerLimit,()=>{var c=Forward();c.Scan(new(false,true,true,true),20);return c;}),
            (ApplicatorFault.SensorConflict,()=>{var c=Forward();c.Scan(new(true,true,true),20);return c;}),
            (ApplicatorFault.ForwardTimeout,()=>{var c=Forward();c.Scan(new(false,true),5000);return c;}),
            (ApplicatorFault.LabelNotReleased,()=>{var c=Returning();c.Scan(new(false,true),300);return c;}),
            (ApplicatorFault.SensorConflict,()=>{var c=Returning();c.Scan(new(true,false,true),300);return c;}),
            (ApplicatorFault.ReturnTimeout,()=>{var c=Returning();c.Scan(new(false,false),5000);return c;}),
            (ApplicatorFault.PermissionLost,()=>{var c=Forward();c.Scan(Home with{Label=true,Permit=false},20);return c;}),
            (ApplicatorFault.InvalidParameters,()=>{var c=new ApplicatorCycle(new(){LabelReleaseDelayMs=5000});c.Scan(Home,0);return c;})
        };
        foreach(var(expected,make) in cases) {
            var c=make();Check(c.Step==ApplicatorStep.Fault&&c.Fault==expected,"Wrong alarm: expected "+expected+", got "+c.Fault);
            Check(!c.Blow&&!c.Vacuum&&!c.ForwardValve&&c.BackValve(Home with{Permit=false})&&!c.BackValve(Home with{Enable=false})&&
                !c.SuccessPulse&&c.AppliedSequence==0,"Fault allowed a process output or changed the upward hold: "+expected);
        }
        var restarted=Forward();
        restarted.Scan(Home with{Permit=false},20);
        restarted.Scan(Home,0,new(PlcCommandCode.Apply,42),firstScan:true);
        Check(restarted.Step==ApplicatorStep.Idle&&restarted.Fault==ApplicatorFault.None&&!restarted.Ready&&
            !restarted.Blow&&!restarted.ForwardValve&&restarted.BackValve(Home)&&!restarted.SuccessPulse&&restarted.PrintPermitSequence==0,
            "Restart must clear the old fault and keep only the enabled upward hold.");
        restarted.Scan(Home,20,new(PlcCommandCode.AnnouncePrint,42));
        Check(restarted.Ready&&!restarted.Blow,"Restart replayed the interrupted job.");
        var reset=Returning();reset.Scan(new(false,false),5000);
        var unsafeInputs=new ApplicatorInputs(Home:false,Label:true,Permit:false,Enable:false);
        reset.Scan(unsafeInputs,0,new(PlcCommandCode.Reset,100));
        Check(reset.Step==ApplicatorStep.Idle&&reset.Fault==ApplicatorFault.None&&!reset.Ready&&!reset.SuccessPulse&&reset.AppliedSequence==0,"Reset failed to acknowledge or fabricated application success.");
        reset.Scan(unsafeInputs,20,new(PlcCommandCode.AnnouncePrint,100));
        Check(!reset.Ready&&!reset.Vacuum&&!reset.Blow&&!reset.ForwardValve&&!reset.BackValve(unsafeInputs),"Reset bypassed the physical conditions.");
        reset.Scan(Home,20);
        Check(reset.Ready,"Clean home did not release the reset hold.");
        foreach(bool contact in new[]{false,true}) {
            var lost=Forward();var input=new ApplicatorInputs(Home:false,PadContact:contact);
            lost.Scan(input,20);
            Check(lost.Step==ApplicatorStep.Returning&&lost.BackValve(input)&&!lost.ForwardValve&&!lost.Vacuum,"Label loss did not reverse in the same scan.");
            lost.Scan(Home,20);
            Check(lost.Fault==ApplicatorFault.LabelLost&&lost.AppliedSequence==0&&!lost.SuccessPulse,"Label loss was not latched at home or was recorded as an application.");
        }
        return Task.CompletedTask;
    }
    public static async Task ProductMismatch() {
        await using var f=new Fixture(includeLines:true);
        var line=f.LinePlcs[UnitKind.Roll];
        line.ProductCode="654321  ";line.Ready=false;line.ApplyRequest=true;
        f.Settings.ApplyTimeoutMs=300;await f.Start();
        // Checkbox admission is active already. A legacy SetRunning(true) here races
        // with the worker recording the mismatch and correctly throws once it does.
        f.State.SetDatabase(true);f.State.SetMarking(UnitKind.Pallet,false);
        await Eventually(()=>f.State.Snapshot().BatchChanges?.Length==1);
        var commands=new OperatorCommands(f.State,f.Repository,f.Markers.Values);
        Check(!(await commands.ExecuteAsync(new(Guid.NewGuid(),CommandKind.Print,MarkerId.Roll),default)).Accepted,"Manual print bypassed the product mismatch.");
        var s=f.State.Snapshot();Check(!s.Running&&s.BatchChanges![0].LineProductCode=="654321","Mismatch did not pause and request a batch change.");
        await Task.Delay(450);
        Check(f.Printers.Values.All(p=>p.Calls==0)&&f.Repository.Jobs.Length==0&&line.Completions==0&&line.Rejections==0,"Mismatch printed, acknowledged production or was replaced by a label timeout.");
    }
    public static async Task SeparateApplyRequest() {
        await using var f=new Fixture(includeLines:true);
        f.LinePlcs[UnitKind.Roll].Ready=false;f.LinePlcs[UnitKind.Roll].ProductCode="100241  ";
        await f.Start();f.State.SetDatabase(true);f.State.SetMarking(UnitKind.Pallet,false);f.State.SetRunning(true);
        await Eventually(()=>f.State.Snapshot().Markers.Single(m=>m.Id==MarkerId.Roll).CanApply);
        await Eventually(()=>f.LinePlcs[UnitKind.Roll].Preparations==1);
        await Task.Delay(150);Check(f.Plcs[MarkerId.Roll].Applications==0&&f.LinePlcs[UnitKind.Roll].Completions==0,"Preparation automatically applied the label.");
        f.State.SetRunning(false);
        var commands=new OperatorCommands(f.State,f.Repository,f.Markers.Values);
        Check(f.State.Snapshot().Marking!.RollAutomaticBusy,"Waiting line cycle did not retain ownership.");
        foreach(var kind in new[]{CommandKind.Print,CommandKind.Apply,CommandKind.Reset})
            Check(!(await commands.ExecuteAsync(new(Guid.NewGuid(),kind,MarkerId.Roll),default)).Accepted,"Manual command bypassed an admitted automatic cycle.");
        Check(!f.Markers[MarkerId.Roll].TryQueue(MarkerAction.ApplyLast,"bypass",f.Roll,out _),"Direct manual queue bypassed line ownership.");
        f.LinePlcs[UnitKind.Roll].ApplyRequest=true;
        await Eventually(()=>f.LinePlcs[UnitKind.Roll].Completions==1);
        Check(f.Plcs[MarkerId.Roll].Applications==1&&f.Repository.Jobs.Single().Stage==JobStage.Applied,"Matching apply request did not complete exactly once.");
    }
    public static async Task EarlyApplyTimeout() {
        foreach(bool printing in new[]{false,true}) {
            await using var f=new Fixture(includeLines:true);
            var line=f.LinePlcs[UnitKind.Roll];var app=f.Plcs[MarkerId.Roll];
            line.Ready=false;line.ApplyRequest=!printing;app.Ready=printing;app.ConfirmPrint=false;
            f.Settings.ApplyTimeoutMs=900;f.Settings.PrintedTimeoutMs=5000;
            await f.Start();f.State.SetMarking(UnitKind.Pallet,false);f.State.SetDatabase(true);
            f.State.SetMarking(UnitKind.Roll,false);f.State.SetMarking(UnitKind.Roll,true);
            if(printing) {
                await Eventually(()=>f.Printers[MarkerId.Roll].Calls==1);
                line.ApplyRequest=true;
            }
            await Eventually(()=>line.Rejections==1);
            Check(line.Completions==0&&line.Preparations==0&&app.Applications==0,"A timed-out request moved the applicator or got a success acknowledgement.");
            await Eventually(()=>f.State.Snapshot().Journal.Any(e=>e.Message.Contains("нет готовой этикетки для нанесения",StringComparison.Ordinal)));
            Check(f.Printers[MarkerId.Roll].Calls==(printing?1:0),$"Unexpected number of print jobs after timeout ({printing} ready, {f.Printers[MarkerId.Roll].Calls} calls).");
            if(printing)Check(f.Repository.Jobs.Single().Stage==JobStage.Uncertain,"A possibly printed label was lost from recovery.");
            app.ConfirmPrint=true;app.CompletePrint();
            await Task.Delay(150);
            Check(line.Rejections==1&&app.Applications==0,"A late label revived a rejected line request.");
        }
    }
    public static async Task ChangedUnit() {
        await using var f=new Fixture(includeLines:true);await f.Start();f.State.SetDatabase(true);f.State.SetMarking(UnitKind.Pallet,false);f.State.SetRunning(true);
        await Eventually(()=>f.State.Snapshot().Markers.Single(m=>m.Id==MarkerId.Roll).CanApply);
        f.LinePlcs[UnitKind.Roll].UnitNumber++;
        await Eventually(()=>f.Repository.Jobs.Single().Stage==JobStage.Uncertain);
        Check(f.Plcs[MarkerId.Roll].Applications==0&&f.LinePlcs[UnitKind.Roll].Completions==0,"Changed unit received a prepared label or success.");
        Check(!f.State.Running,"A failed accepted line cycle did not pause new requests.");
        Check(!f.State.Snapshot().Markers.Single(m=>m.Id==MarkerId.Roll).CanApply,"Invalid prepared label was offered for manual application.");
    }
    public static async Task PalletBarrier() {
        await using var f=new Fixture(includeLines:true);f.Plcs[MarkerId.PalletSide2].NoLabelFailures=1;await f.Start();
        f.State.SetDatabase(true);f.State.SetMarking(UnitKind.Roll,false);f.LinePlcs[UnitKind.Pallet].ApplyRequest=true;f.State.SetRunning(true);
        await Eventually(()=>f.LinePlcs[UnitKind.Pallet].Rejections==1);
        await Eventually(()=>f.Repository.Jobs.All(j=>j.Stage==JobStage.Uncertain));
        Check(f.Repository.Jobs.Length==2&&f.Plcs.Values.All(p=>p.Applications==0)&&f.LinePlcs[UnitKind.Pallet].Completions==0&&f.LinePlcs[UnitKind.Pallet].Preparations==0,"One pallet side applied before both sides were prepared.");
    }
    public static async Task PalletLabelLostDuringPreparation() {
        await using var f=new Fixture(includeLines:true);f.Settings.PrintedTimeoutMs=2000;f.Plcs[MarkerId.PalletSide2].ConfirmPrint=false;
        await f.Start();f.State.SetDatabase(true);f.State.SetMarking(UnitKind.Roll,false);f.State.SetRunning(true);
        await Eventually(()=>f.State.Snapshot().Markers.Single(m=>m.Id==MarkerId.PalletSide1).CanApply);
        await Eventually(()=>f.Printers[MarkerId.PalletSide2].Calls==1);
        f.Plcs[MarkerId.PalletSide1].ClearLabel();
        await Eventually(()=>!f.State.Snapshot().Markers.Single(m=>m.Id==MarkerId.PalletSide1).CanApply);
        f.Plcs[MarkerId.PalletSide2].ConfirmPrint=true;f.Plcs[MarkerId.PalletSide2].CompletePrint();
        await Eventually(()=>f.LinePlcs[UnitKind.Pallet].Rejections==1);
        Check(f.LinePlcs[UnitKind.Pallet].Preparations==0&&f.LinePlcs[UnitKind.Pallet].Completions==0&&f.Plcs.Values.All(p=>p.Applications==0),"Preparation was announced after the first side lost its label.");
    }
    public static async Task WrongApplySequence() {
        await using var f=new Fixture(includeLines:true);await f.Start();f.State.SetDatabase(true);f.State.SetMarking(UnitKind.Pallet,false);f.State.SetRunning(true);
        await Eventually(()=>f.State.Snapshot().Markers.Single(m=>m.Id==MarkerId.Roll).CanApply);
        f.LinePlcs[UnitKind.Roll].ApplySequence=2;f.LinePlcs[UnitKind.Roll].ApplyRequest=true;
        await Eventually(()=>f.LinePlcs[UnitKind.Roll].Rejections==1);
        Check(f.Plcs[MarkerId.Roll].Applications==0&&f.LinePlcs[UnitKind.Roll].Completions==0,"A stale apply sequence moved the applicator.");
    }
    public static async Task MissingPrintPermit() {
        await using var f=new Fixture();f.Settings.PrepareAckTimeoutMs=100;f.Settings.Markers[0].MaxPrintAttempts=3;f.Plcs[MarkerId.Roll].IssuePrintPermit=false;await f.Start();
        Check(f.Markers[MarkerId.Roll].TryQueue(MarkerAction.PrintOnly,"no-permit",f.Roll,out var done),"Queue rejected.");
        try{await done;throw new Exception("Missing permit accepted.");}catch(TimeoutException){}
        Check(f.Printers[MarkerId.Roll].Calls==0,"Printer was sent data before the PLC air-assist permit.");
    }
    public static async Task PrintRetries() {
        await using(var f=new Fixture()) {
            // This checks retry eligibility/counts, not sub-second scheduler latency on a loaded Windows runner.
            f.Settings.PrepareAckTimeoutMs=1000;f.Settings.PrintedTimeoutMs=1000;f.Settings.ApplyTimeoutMs=1500;
            f.Settings.Markers[0].MaxPrintAttempts=2;f.Settings.Markers[0].PrintRetryDelayMs=100;f.Plcs[MarkerId.Roll].NoLabelFailures=1;await f.Start();
            Check(f.Markers[MarkerId.Roll].TryQueue(MarkerAction.PrintAndApply,"retry",f.Roll,out var done),"Queue rejected.");await done.WaitAsync(TimeSpan.FromSeconds(4));
            Check(f.Printers[MarkerId.Roll].Calls==2&&f.Repository.Jobs.Count(j=>j.Stage==JobStage.Uncertain)==1&&f.Repository.Jobs.Count(j=>j.Stage==JobStage.Applied)==1,"Retry did not preserve a separate audit of both physical print attempts.");
        }
        await using(var f=new Fixture()) {
            f.Settings.PrepareAckTimeoutMs=1000;f.Settings.PrintedTimeoutMs=1000;f.Settings.ApplyTimeoutMs=1500;
            f.Settings.Markers[0].MaxPrintAttempts=2;f.Printers[MarkerId.Roll].Fail=true;await f.Start();
            f.Markers[MarkerId.Roll].TryQueue(MarkerAction.PrintOnly,"network",f.Roll,out var done);
            try{await done;throw new Exception("Network failure accepted.");}catch(PrintDeliveryException){}
            Check(f.Printers[MarkerId.Roll].Calls==1,"Uncertain transport result triggered automatic reprint.");
        }
        await using(var f=new Fixture()) {
            f.Settings.PrepareAckTimeoutMs=1000;f.Settings.PrintedTimeoutMs=1000;f.Settings.ApplyTimeoutMs=1500;
            f.Settings.Markers[0].MaxPrintAttempts=2;f.Settings.Markers[0].PrintRetryDelayMs=100;f.Plcs[MarkerId.Roll].NoLabelFailures=5;await f.Start();
            f.Markers[MarkerId.Roll].TryQueue(MarkerAction.PrintOnly,"exhausted",f.Roll,out var done);
            try{await done;throw new Exception("Retry limit ignored.");}catch(PlcFaultException){}
            Check(f.Printers[MarkerId.Roll].Calls==2,"Print attempt limit was exceeded.");
        }
    }
}
