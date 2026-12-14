using PackLabelling.Contracts;
using PackLabelling.Core;

internal static class ApplicatorCycleChecks {
    private static readonly ApplicatorInputs Home=new();
    private static void Check(bool value,string message){if(!value)throw new Exception(message);}
    private static async Task Eventually(Func<bool> condition,int ms=4000){using var timeout=new CancellationTokenSource(ms);while(!condition())await Task.Delay(20,timeout.Token);}
    private static ApplicatorCycle Printing(){var c=new ApplicatorCycle(new());c.Scan(Home,0,new(PlcCommandCode.AnnouncePrint,42));c.Scan(Home,100);return c;}
    private static ApplicatorCycle Prepared(){var c=Printing();c.Scan(Home with{Label=true},20);c.Scan(Home with{Label=true},100);return c;}
    private static ApplicatorCycle Forward(){var c=Prepared();c.Scan(Home with{Label=true},0,new(PlcCommandCode.Apply,42));return c;}
    private static ApplicatorCycle Returning(){var c=Forward();c.Scan(new(false,true,true),20);return c;}
    public static Task Nominal() {
        var lead=new ApplicatorCycle(new());lead.Scan(Home,0,new(PlcCommandCode.AnnouncePrint,42));
        Check(lead.Blow&&lead.PrintPermitSequence==0&&lead.Step==ApplicatorStep.AirAssist,"Printing was permitted before the air-assist lead time.");
        lead.Scan(Home,99);Check(lead.PrintPermitSequence==0,"Air-assist lead time was shortened.");
        var c=Printing();Check(c.Blow&&!c.Vacuum&&!c.ForwardValve&&c.PrintPermitSequence==42,"Air assist was not established before printing.");
        c.Scan(Home with{Label=true},20);
        Check(c.Step==ApplicatorStep.VacuumOverlap&&c.Blow&&c.Vacuum&&c.PrintedSequence==0,"The label sensor did not start the air and vacuum overlap.");
        c.Scan(Home with{Label=true},99);
        Check(c.Blow&&c.Vacuum&&!c.LabelReady,"The overlap ended too soon.");
        c.Scan(Home with{Label=true},1);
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
            (ApplicatorFault.NoLabelAfterPrint,()=>{var c=Printing();c.Scan(Home,15000);return c;}),
            (ApplicatorFault.LabelLost,()=>{var c=Prepared();c.Scan(Home,20);return c;}),
            (ApplicatorFault.NoMarkingObject,()=>{var c=Forward();c.Scan(new(false,true,false,true),20);return c;}),
            (ApplicatorFault.SensorConflict,()=>{var c=Forward();c.Scan(new(true,true,false,true),20);return c;}),
            (ApplicatorFault.SensorConflict,()=>{var c=Forward();c.Scan(new(true,true,true),20);return c;}),
            (ApplicatorFault.ForwardTimeout,()=>{var c=Forward();c.Scan(new(false,true),5000);return c;}),
            (ApplicatorFault.LabelNotReleased,()=>{var c=Returning();c.Scan(new(false,true),300);return c;}),
            (ApplicatorFault.SensorConflict,()=>{var c=Returning();c.Scan(new(true,false,true),300);return c;}),
            (ApplicatorFault.ReturnTimeout,()=>{var c=Returning();c.Scan(new(false,false),5000);return c;}),
            (ApplicatorFault.PermissionLost,()=>{var c=Forward();c.Scan(Home with{Label=true,Enable=false},20);return c;}),
            (ApplicatorFault.InvalidParameters,()=>{var c=new ApplicatorCycle(new(){LabelReleaseDelayMs=5000});c.Scan(Home,0);return c;})
        };
        foreach(var(expected,make) in cases) {
            var c=make();Check(c.Step==ApplicatorStep.Fault&&c.Fault==expected,"Wrong alarm: expected "+expected+", got "+c.Fault);
            Check(!c.Blow&&!c.Vacuum&&!c.ForwardValve&&c.BackValve(Home)&&!c.BackValve(Home with{Enable=false})&&
                !c.SuccessPulse&&c.AppliedSequence==0,"Fault allowed a process output or changed the upward hold: "+expected);
        }
        var restarted=Forward();
        restarted.Scan(Home with{Enable=false},20);
        restarted.Scan(Home,0,new(PlcCommandCode.Apply,42),firstScan:true);
        Check(restarted.Step==ApplicatorStep.Idle&&restarted.Fault==ApplicatorFault.None&&restarted.Ready&&
            !restarted.Blow&&!restarted.ForwardValve&&restarted.BackValve(Home)&&!restarted.SuccessPulse&&restarted.PrintPermitSequence==0,
            "Restart must clear the old fault and keep only the enabled upward hold.");
        restarted.Scan(Home,20,new(PlcCommandCode.AnnouncePrint,42));
        Check(restarted.Ready&&!restarted.Blow,"Restart replayed the interrupted job.");
        var reset=Returning();reset.Scan(new(false,false),5000);
        var unsafeInputs=new ApplicatorInputs(Home:false,Label:true,Enable:false);
        reset.Scan(unsafeInputs,0,new(PlcCommandCode.Reset,100));
        Check(reset.Step==ApplicatorStep.Idle&&reset.Fault==ApplicatorFault.None&&reset.Ready&&!reset.SuccessPulse&&reset.AppliedSequence==0,"Reset failed to acknowledge or fabricated application success.");
        reset.Scan(unsafeInputs,20,new(PlcCommandCode.AnnouncePrint,100));
        Check(reset.Ready&&!reset.Vacuum&&!reset.Blow&&!reset.ForwardValve&&!reset.BackValve(unsafeInputs),"Reset bypassed the physical conditions.");
        reset.Scan(Home,20);
        Check(reset.Ready,"Clean home did not release the reset hold.");
        foreach(bool contact in new[]{false,true}) {
            var lost=Forward();var input=new ApplicatorInputs(Home:false,PadContact:contact);
            lost.Scan(input,20);
            Check(lost.Step==ApplicatorStep.Returning&&lost.BackValve(input)&&!lost.ForwardValve&&!lost.Vacuum,"Label loss did not reverse in the same scan.");
            lost.Scan(Home,20);
            Check(lost.Fault==ApplicatorFault.LabelLost&&lost.AppliedSequence==0&&!lost.SuccessPulse,"Label loss was not latched at home or was recorded as an application.");
        }
        var contactAtLimit=Forward();
        var lowerPosition=new ApplicatorInputs(Home:false,Label:true,PadContact:true,LowerLimit:true);
        contactAtLimit.Scan(lowerPosition,20);
        Check(contactAtLimit.Step==ApplicatorStep.Returning&&contactAtLimit.BackValve(lowerPosition)&&contactAtLimit.Fault==ApplicatorFault.None,
            "Pad contact at the lower limit must start a normal return.");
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
        Check(!f.State.Snapshot().Markers.Single(m=>m.Id==MarkerId.Roll).ManualLabelReady,"An automatic label appeared eligible for manual application.");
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
    public static async Task ManualPrintAndApply() {
        await using var f=new Fixture();await f.Start();
        f.State.SetDatabase(true);
        var fields=System.Collections.Immutable.ImmutableSortedDictionary.Create<string,string>()
            .Add("QREnabled","1").Add("QRSiteAddress","01").Add("QRManufacturer","02");
        f.State.SetProduct(f.Roll.Product);
        f.State.SetUnit(f.Roll with{LabelFields=fields});
        var commands=new OperatorCommands(f.State,f.Repository,f.Markers.Values);
        Task<UiReply> Send(CommandKind kind)=>commands.ExecuteAsync(new(Guid.NewGuid(),kind,MarkerId.Roll),default);
        f.Plcs[MarkerId.Roll].FailReads=true;
        await Eventually(()=>f.State.Frame(MarkerId.Roll.ToString()) is null);
        for(int i=0;i<2;i++) {
            var print=await Send(CommandKind.Print);
            Check(print.Accepted,"Manual print was rejected: "+print.Message);
            var job=f.Repository.Jobs.MaxBy(job=>job.Sequence)!;
            Check(LabelIdentity.UnitHash(print.Snapshot.Roll!)==LabelIdentity.UnitHash(job.Unit),
                "The main preview still uses roll data from before the manual QR was generated.");
        }
        Check(f.Repository.Jobs.Select(job=>job.Unit.LabelFields!["УникКод"]).Distinct().Count()==2,"Manual reprint reused a QR.");
        Check(f.Printers[MarkerId.Roll].Calls==2&&f.Plcs[MarkerId.Roll].Applications==0&&
            !(await Send(CommandKind.Apply)).Accepted,"Print-only interacted with the disconnected applicator.");
    }
    public static async Task OfflinePrinterInterlock() {
        foreach(bool loseBeforeApply in new[]{false,true}) {
            await using var f=new Fixture(includeLines:true);
            var app=f.Plcs[MarkerId.Roll];
            var line=f.LinePlcs[UnitKind.Roll];
            var printer=f.Settings.Markers.Single(m=>m.Id==MarkerId.Roll);
            printer.Transport="WindowsDriver";
            printer.WindowsPrinterName="Test queue";
            var target=DeviceAvailabilityWorker.Targets(f.Settings).Single(t=>t.Kind==NetworkDeviceKind.Printer&&t.Id=="Roll");
            f.Settings.Simulation=false;
            void SetPrinter(DeviceProbeStatus status)=>f.State.Availability(target,new(status,"Очередь Windows"));
            SetPrinter(DeviceProbeStatus.Unreachable);
            await f.Start();
            f.State.SetMarking(UnitKind.Pallet,false);
            f.State.ResetCycleHold(MarkerId.Roll);
            f.State.SetDatabase(true);
            await Eventually(()=>f.State.Snapshot().Problems?.Any(p=>p.Message=="Принтер недоступен.")==true);
            Check(app.Announcements==0&&f.Printers[MarkerId.Roll].Calls==0&&
                f.Repository.Jobs.Length==0&&!f.State.Snapshot().Markers.Single(m=>m.Id==MarkerId.Roll).ManualCycleReady.GetValueOrDefault(),
                "Offline printer admitted automatic preparation or made the manual cycle available.");
            var commands=new OperatorCommands(f.State,f.Repository,f.Markers.Values,options:f.Settings);
            var manual=await commands.ExecuteAsync(new(Guid.NewGuid(),CommandKind.PrintAndApply,MarkerId.Roll,ManualUnitNumber:"34827"),default);
            Check(!manual.Accepted&&manual.Message=="Принтер недоступен.","Offline printer admitted a manual cycle or hid the reason.");
            var blockedCommand=loseBeforeApply?PlcCommandCode.Apply:PlcCommandCode.AnnouncePrint;
            app.OnBeforeCommit=code=>{if(code==blockedCommand)SetPrinter(DeviceProbeStatus.Unreachable);};
            SetPrinter(DeviceProbeStatus.Reachable);
            if(loseBeforeApply) {
                await Eventually(()=>line.Preparations==1);
                line.ApplyRequest=true;
            }
            await Eventually(()=>line.Rejections==1);
            Check(app.Applications==0&&line.Completions==0&&app.Announcements==(loseBeforeApply?1:0)&&
                f.Printers[MarkerId.Roll].Calls==(loseBeforeApply?1:0)&&f.State.Frame("Roll") is not null,
                "Printer loss committed a blocked PLC command, acknowledged success or interrupted the PLC link.");
        }
    }
    public static async Task EarlyApplyTimeout() {
        foreach(bool printing in new[]{false,true}) {
            await using var f=new Fixture(includeLines:true);
            var line=f.LinePlcs[UnitKind.Roll];var app=f.Plcs[MarkerId.Roll];
            line.Ready=false;line.ApplyRequest=!printing;app.IssuePrintPermit=printing;app.ConfirmPrint=false;
            f.Settings.ApplyTimeoutMs=900;f.Settings.PrintedTimeoutMs=5000;f.Settings.PrepareAckTimeoutMs=5000;
            await f.Start();f.State.SetMarking(UnitKind.Pallet,false);f.State.SetDatabase(true);
            f.State.ResetCycleHold(MarkerId.Roll);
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
    public static async Task ManualAfterLineTimeout() {
        await using var f=new Fixture(includeLines:true);
        var line=f.LinePlcs[UnitKind.Roll];
        var app=f.Plcs[MarkerId.Roll];
        line.ApplyRequest=true;
        app.IssuePrintPermit=false;
        f.Settings.ApplyTimeoutMs=250;
        f.Settings.PrepareAckTimeoutMs=5000;
        await f.Start();
        f.State.SetProduct(await f.Repository.GetProductAsync("100241",default));
        f.State.SetMarking(UnitKind.Pallet,false);
        f.State.SetDatabase(true);
        f.State.ResetCycleHold(MarkerId.Roll);
        await Eventually(()=>line.Rejections>0&&!f.State.LineBusy(UnitKind.Roll));
        Check(line.ApplyRequest&&app.Applications==0&&f.Printers[MarkerId.Roll].Calls==0,"Timeout did not leave the late line signal for the test.");
        app.ClearLabel();
        await Eventually(()=>f.State.Frame(MarkerId.Roll.ToString())?.Cycle==ApplicatorStep.Idle);

        var commands=new OperatorCommands(f.State,f.Repository,f.Markers.Values,options:f.Settings,rollRecovery:f.Repository);
        Task<UiReply> PrintAndApply(string number="34827")=>commands.ExecuteAsync(new(Guid.NewGuid(),CommandKind.PrintAndApply,MarkerId.Roll,ManualUnitNumber:number),default);
        var lineId=f.Settings.Plcs.Single(p=>p.Role==PlcRole.RollLine).Id;
        line.ApplySequence=2;
        await Eventually(()=>f.State.Frame(lineId)?.ApplyRequestSequence==2);
        Check(!(await PrintAndApply()).Accepted,"A still pending apply request was ignored.");
        line.ApplySequence=1;
        await Eventually(()=>f.State.Frame(lineId)?.ApplyRequestSequence==1);

        app.IssuePrintPermit=true;
        line.ProductCode="654321";
        await Task.Delay(250);
        Check(!f.State.LineBusy(UnitKind.Roll)&&f.Printers[MarkerId.Roll].Calls==0,"The held apply bit revived a rejected request.");
        Check(f.State.Snapshot().Markers.Single(m=>m.Id==MarkerId.Roll).ManualCycleReady==true,"An idle applicator was unavailable for manual operation.");
        Check(f.State.Snapshot().RollAtApplicator==34827,"The manual form has no roll number from the held request.");
        Check(!(await PrintAndApply("1112")).Accepted,"Another roll was allowed to finish the held request.");
        var manual=await PrintAndApply();
        Check(manual.Accepted,manual.Message);
        await Eventually(()=>line.Completions==1&&f.State.Snapshot().RollAtApplicator is null);
        Check(f.Printers[MarkerId.Roll].Calls==1&&app.Applications==1&&
            f.Repository.Jobs.Single(j=>j.Stage==JobStage.Applied).Unit.Product.Code=="100241",
            "Manual application did not complete the matching line request with the selected article.");
    }

    public static async Task ResetAfterLineTimeout() {
        await using var f=new Fixture(includeLines:true);
        var line=f.LinePlcs[UnitKind.Roll];
        var app=f.Plcs[MarkerId.Roll];
        line.ApplyRequest=true;
        app.IssuePrintPermit=false;
        f.Settings.ApplyTimeoutMs=250;
        await f.Start();
        f.State.SetMarking(UnitKind.Pallet,false);
        f.State.SetDatabase(true);
        f.State.SetRunning(true);
        await Eventually(()=>line.Rejections>0&&!f.State.LineBusy(UnitKind.Roll));
        app.ClearLabel();
        await Eventually(()=>f.State.Frame(MarkerId.Roll.ToString())?.Cycle==ApplicatorStep.Idle);
        app.IssuePrintPermit=true;
        await Task.Delay(150);
        Check(f.Printers[MarkerId.Roll].Calls==0,"A rejected request printed before operator reset.");
        var commands=new OperatorCommands(f.State,f.Repository,f.Markers.Values,options:f.Settings);
        var reset=await commands.ExecuteAsync(new(Guid.NewGuid(),CommandKind.Reset,MarkerId.Roll),default);
        Check(reset.Accepted,reset.Message);
        await Eventually(()=>line.Completions==1);
        Check(f.Printers[MarkerId.Roll].Calls==1&&app.Applications==1,"Reset did not finish the held request exactly once.");
    }

    public static async Task WinderCompletionIdentity() {
        await using var f=new Fixture(includeLines:true);
        var line=f.LinePlcs[UnitKind.Roll];
        line.UnitNumber=1131;
        line.OfferedSequence=line.ApplySequence=40;
        line.ApplyRequest=line.HoldLineRequests=true;
        int failures=0;
        line.OnBeforeCommit=code=>{
            if(code==PlcCommandCode.Complete&&Interlocked.Increment(ref failures)==1)throw new IOException("Completion connection interrupted.");
        };
        await f.Start();
        f.State.SetMarking(UnitKind.Pallet,false);
        f.State.SetDatabase(true);
        f.State.SetRunning(true);
        await Eventually(()=>line.Completions==1);
        Check(failures>=2&&f.Printers[MarkerId.Roll].Calls==1&&f.Plcs[MarkerId.Roll].Applications==1,
            "The completion retry printed again or applied twice.");
        line.UnitNumber=1132;
        await Eventually(()=>f.State.Frame("RollLine")?.UnitNumber==1132);
        int writes=line.CompletionWrites;
        await Task.Delay(1200);
        Check(line.CompletionWrites==writes&&f.Printers[MarkerId.Roll].Calls==1,"The old completion was sent for a different roll.");
        line.OfferedSequence=line.ApplySequence=41;
        await Eventually(()=>line.Completions==2);
        Check(f.Printers[MarkerId.Roll].Calls==2&&f.Plcs[MarkerId.Roll].Applications==2,
            "The new sequence did not process both requests with the request bits still held.");
    }

    public static async Task WinderPcAllocates() {
        await using var f=new Fixture(includeLines:true);
        var line=f.LinePlcs[UnitKind.Roll];
        var settings=f.Settings.Plcs.Single(p=>p.Role==PlcRole.RollLine);
        line.ContractVersion=5;
        line.UnitNumber=1132;
        line.ProductCode="";
        line.OfferedSequence=line.ApplySequence=0;
        line.WinderOffer=1;
        line.WinderOfferActive=line.ApplyRequest=line.HoldLineRequests=true;
        var historical=$"{settings.Id}/{settings.SequenceEpoch}/47";
        await f.Repository.AcceptRequestAsync(historical,default,"001131");
        await f.Repository.SetRequestStageAsync(historical,RequestStage.Completed,default);
        int allocations=0;
        line.OnBeforeCommit=code=>{
            if(code==PlcCommandCode.AssignWinderCycle&&line.WinderSession!=0&&Interlocked.Increment(ref allocations)==1)
                throw new IOException("Number assignment dropped.");
        };
        await f.Start();f.State.SetMarking(UnitKind.Pallet,false);f.State.SetDatabase(true);f.State.SetRunning(true);
        await Eventually(()=>line.WinderSession!=0);
        await Task.Delay(250);
        Check(line.LastCycleAssignment==0&&allocations==0,"A roll without an EKN committed a cycle allocation.");
        line.ProductCode="100241";
        await Eventually(()=>line.Completions==1);
        uint first=line.LastCycleAssignment;
        string offer=$"{settings.Id}/{settings.SequenceEpoch}/{line.WinderSession}/1";
        Check(allocations>=2&&first==await f.Repository.AllocateWinderCycleAsync(offer,"001132/100241",default),
            "An assignment retry did not reuse the number recorded in SQL.");
        Check(f.Printers[MarkerId.Roll].Calls==1&&f.Repository.Jobs.Single().RequestKey==$"{settings.Id}/{settings.SequenceEpoch}/pc/{first}",
            "A new roll used legacy history or printed more than once.");
        line.OfferedSequence=line.ApplySequence=0;
        line.WinderOffer=2;
        await Eventually(()=>line.Completions==2);
        Check(line.LastCycleAssignment!=first&&f.Printers[MarkerId.Roll].Calls==2,
            "Rewrapping the same roll did not receive another number.");
    }

    public static async Task ChangedUnit() {
        await using var f=new Fixture(includeLines:true);await f.Start();f.State.SetDatabase(true);f.State.SetMarking(UnitKind.Pallet,false);f.State.SetRunning(true);
        await Eventually(()=>f.State.Snapshot().Markers.Single(m=>m.Id==MarkerId.Roll).CanApply);
        f.LinePlcs[UnitKind.Roll].UnitNumber++;
        await Eventually(()=>f.Repository.Jobs.Single().Stage==JobStage.Failed);
        Check(f.Plcs[MarkerId.Roll].Applications==0&&f.LinePlcs[UnitKind.Roll].Completions==0,"Changed unit received a prepared label or success.");
        Check(!f.State.Running,"A failed accepted line cycle did not pause new requests.");
        Check(!f.State.Snapshot().Markers.Single(m=>m.Id==MarkerId.Roll).CanApply,"Invalid prepared label was offered for manual application.");
    }
    public static async Task ResetRecoversAtSecondPosition() {
        await using var f=new Fixture(includeLines:true,recoveries:true);
        var line=f.LinePlcs[UnitKind.Roll];
        var app=f.Plcs[MarkerId.Roll];
        line.UnitNumber=1881;
        await f.Start();f.State.SetDatabase(true);f.State.SetMarking(UnitKind.Pallet,false);f.State.SetRunning(true);
        await Eventually(()=>line.Preparations==1);
        line.Request=false;
        line.UnitNumber=1886;line.ApplySequence=2;line.ApplyRequest=true;
        await Eventually(()=>!f.State.LineBusy(UnitKind.Roll)&&f.Repository.Jobs.Single().Stage==JobStage.Uncertain);
        Check(app.Applications==0&&line.Completions==0,"The mismatched label was applied.");
        var commands=new OperatorCommands(f.State,f.Repository,f.Markers.Values,options:f.Settings,rollRecovery:f.Repository);
        var reset=await commands.ExecuteAsync(new(Guid.NewGuid(),CommandKind.Reset,MarkerId.Roll),default);
        Check(reset.Accepted,"Reset was rejected: "+reset.Message);
        Check(f.Printers[MarkerId.Roll].Calls==1&&f.State.RollResume is null,"Reset bypassed the operator decision.");
        var pending=(await f.Repository.ReadRollRecoveriesAsync(default)).Single();
        var retry=await commands.ExecuteAsync(new(Guid.NewGuid(),CommandKind.RetryApplication,JobId:pending.JobId),default);
        Check(retry.Accepted,"Retry for the current roll was rejected: "+retry.Message);
        await Eventually(()=>line.Completions==1);
        Check(f.Repository.Jobs.Any(j=>j.Unit.Number=="001886"&&j.Stage==JobStage.Applied)&&app.Applications==1,
            "The retry did not print for the roll on the second position.");
        await Task.Delay(250);
        Check(f.Printers[MarkerId.Roll].Calls==2&&app.Applications==1,"A held request duplicated recovered printing.");
    }
    public static async Task PalletBarrier() {
        await using var f=new Fixture(includeLines:true);f.Plcs[MarkerId.PalletSide2].NoLabelFailures=1;await f.Start();
        f.State.SetDatabase(true);f.State.SetMarking(UnitKind.Roll,false);f.LinePlcs[UnitKind.Pallet].ApplyRequest=true;f.State.SetRunning(true);
        await Eventually(()=>f.LinePlcs[UnitKind.Pallet].Rejections==1);
        await Eventually(()=>f.Repository.Jobs.Any(j=>j.Marker==MarkerId.PalletSide1&&j.Stage==JobStage.Failed)&&
            f.Repository.Jobs.Any(j=>j.Marker==MarkerId.PalletSide2&&j.Stage==JobStage.Uncertain));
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
        await using var f=new Fixture();f.Settings.PrepareAckTimeoutMs=100;f.Plcs[MarkerId.Roll].IssuePrintPermit=false;await f.Start();
        Check(f.Markers[MarkerId.Roll].TryQueue(MarkerAction.PrintOnly,"no-permit",f.Roll,out var done),"Queue rejected.");
        try{await done;throw new Exception("Missing permit accepted.");}catch(TimeoutException){}
        Check(f.Printers[MarkerId.Roll].Calls==0,"Printer was sent data before the PLC air-assist permit.");
    }
    public static async Task MissingLabelRejectsLine() {
        await using var f=new Fixture(includeLines:true);
        f.Plcs[MarkerId.Roll].NoLabelFailures=1;
        f.LinePlcs[UnitKind.Roll].ApplyRequest=true;
        await f.Start();
        f.State.SetMarking(UnitKind.Pallet,false);f.State.SetDatabase(true);f.State.SetRunning(true);
        await Eventually(()=>f.LinePlcs[UnitKind.Roll].Rejections==1);
        string key=$"{f.Settings.Plcs.Single(p=>p.Role==PlcRole.RollLine).Id}/{f.Settings.Plcs.Single(p=>p.Role==PlcRole.RollLine).SequenceEpoch}/1";
        Check((await f.Repository.AcceptRequestAsync(key,default)).Stage==RequestStage.Faulted,"The rejection was not stored for delivery after reconnect.");
        Check(f.Printers[MarkerId.Roll].Calls==1&&f.Repository.Jobs.Single().Stage==JobStage.Uncertain,"A missing label caused an automatic second print.");
        Check(f.Plcs[MarkerId.Roll].Applications==0&&f.LinePlcs[UnitKind.Roll].Completions==0,"A missing label was treated as successful application.");
    }
}
